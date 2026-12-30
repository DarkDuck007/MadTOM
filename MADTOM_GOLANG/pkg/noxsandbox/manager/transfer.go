package manager

import (
	"context"
	"io"
	"math"
	"path"
	"slices"
	"strings"
	"time"

	"github.com/DarkDuck007/madtom/pkg/noxsandbox/agent"
	"github.com/DarkDuck007/madtom/pkg/noxsandbox/config"
	"golang.org/x/sys/unix"
)

// Files that do not fit in one guest frame are moved in chunks, so neither side holds a whole file in memory.
const (
	chunkBytes   = 8 << 20
	chunkTimeout = 2 * time.Minute // a chunk can wait for the VM's disk bandwidth limit
)

func chunkSize(client agent.Client) int {
	return min(chunkBytes, max(1, (client.MaxFrameBytes-8192)/4*3))
}

// startTransfer takes one of the max_file_transfers places.
func (manager *Manager) startTransfer(limit int) (func(), error) {
	manager.mu.Lock()
	defer manager.mu.Unlock()
	if manager.transfers >= limit {
		return nil, Err("capacity", "too many file transfers are running")
	}
	manager.transfers++
	return func() {
		manager.mu.Lock()
		manager.transfers--
		manager.mu.Unlock()
	}, nil
}

// hasRoom reports whether the state disk stays under the watermark with size more bytes on it.
func (manager *Manager) hasRoom(size int64, watermark int) bool {
	var stats unix.Statfs_t
	if err := unix.Statfs(manager.host.StateDir, &stats); err != nil || stats.Blocks == 0 {
		return false
	}
	free := float64(stats.Bavail) - math.Ceil(float64(size)/float64(stats.Bsize))
	return free >= 0 && 100*(1-free/float64(stats.Blocks)) <= float64(watermark)
}

// PutFile streams size bytes of body into /data/inbox/<name> of the chat VM, booting it if needed. The file appears
// only when it is complete.
func (manager *Manager) PutFile(ctx context.Context, chatID int64, name string, size int64, body io.Reader) (string, error) {
	ctx, finish, err := manager.operation(ctx)
	if err != nil {
		return "", err
	}
	defer finish()
	cfg := manager.Config().Sandbox
	if err := allowed(cfg, chatID, manager.Granted(chatID)); err != nil {
		return "", err
	}
	if clean, ok := fileName(name); !ok || clean != name {
		return "", Err("bad_request", "name must be a basename")
	}
	if size > cfg.MaxFileBytes {
		return "", Err("too_large", "file exceeds max_file_bytes")
	}
	if !manager.hasRoom(size, cfg.DiskWatermarkPercent) {
		return "", Err("capacity", "the host disk is nearly full")
	}
	release, err := manager.startTransfer(cfg.MaxFileTransfers)
	if err != nil {
		return "", err
	}
	defer release()

	manager.mu.Lock()
	chat := manager.chat(chatID)
	chat.active++
	manager.mu.Unlock()
	defer func() {
		manager.mu.Lock()
		manager.releaseUse(chat, true)
		manager.mu.Unlock()
	}()
	slot, _, _, _, err := manager.getChatVM(ctx, chat, cfg, time.Now().Add(time.Duration(cfg.Global.QueueTimeoutSeconds)*time.Second))
	if err != nil {
		return "", err
	}
	client, dest, token := manager.client(slot), "/data/inbox/"+name, randomID(8)
	if err := putChunks(ctx, client, dest, token, size, body); err != nil {
		cleanup, cancel := context.WithTimeout(context.WithoutCancel(ctx), 10*time.Second)
		_ = client.AbortPut(cleanup, dest, token)
		cancel()
		manager.protocolFailure(chat, slot, err)
		return "", convertGuestError(err)
	}
	return dest, nil
}

func putChunks(ctx context.Context, client agent.Client, dest, token string, size int64, body io.Reader) error {
	buffer := make([]byte, min(int64(chunkSize(client)), max(size, 1)))
	for offset := int64(0); ; {
		part := buffer[:min(int64(len(buffer)), size-offset)]
		if _, err := io.ReadFull(body, part); err != nil {
			return Err("bad_request", "the upload ended early")
		}
		final := offset+int64(len(part)) == size
		step, cancel := context.WithTimeout(ctx, chunkTimeout)
		err := client.PutChunk(step, dest, token, offset, size, part, final)
		cancel()
		if err != nil || final {
			return err
		}
		offset += int64(len(part))
	}
}

// GetFile streams one file of the chat VM to the writer that start returns once the size is known. Images are refused:
// they leave the VM only re-encoded, through Export.
func (manager *Manager) GetFile(ctx context.Context, chatID int64, guestPath string, start func(size int64) io.Writer) error {
	guestPath, valid := normalizePath(guestPath)
	if !valid {
		return Err("bad_request", "invalid path")
	}
	err := manager.withFiles(ctx, chatID, func(ctx context.Context, client agent.Client, cfg config.Sandbox) error {
		ext := strings.TrimPrefix(strings.ToLower(path.Ext(guestPath)), ".")
		if !slices.Contains(cfg.ExportAllowedExts, ext) || sanitizableFormat(guestPath) != "" {
			return Err("forbidden", "files of this type cannot be streamed")
		}
		release, err := manager.startTransfer(cfg.MaxFileTransfers)
		if err != nil {
			return err
		}
		defer release()
		var out io.Writer
		var first agent.Chunk
		for offset := int64(0); ; {
			step, cancel := context.WithTimeout(ctx, chunkTimeout)
			chunk, err := client.GetChunk(step, guestPath, offset, chunkSize(client))
			cancel()
			if err != nil {
				return err
			}
			if out == nil {
				if chunk.Size > cfg.MaxFileBytes {
					return Err("too_large", "file exceeds max_file_bytes")
				}
				first, out = chunk, start(chunk.Size)
			}
			left := first.Size - offset
			if chunk.Size != first.Size || chunk.MTimeNS != first.MTimeNS || int64(len(chunk.Data)) > left || len(chunk.Data) == 0 && left > 0 {
				return Err("busy", "the file changed while it was read")
			}
			if _, err := out.Write(chunk.Data); err != nil {
				return Err("timeout", "the client stopped reading")
			}
			if offset += int64(len(chunk.Data)); offset == first.Size {
				return nil
			}
		}
	})
	return convertGuestError(err)
}

// Expire wipes a chat VM that nobody used for idleDays. Unlike a plain wipe it does not need root, so it accepts
// only an age that the cleanup settings allow, and checks it against the daemon's own record of use.
func (manager *Manager) Expire(ctx context.Context, chatID int64, idleDays int) error {
	manager.mu.Lock()
	cleanup := manager.cfg.Sandbox.Cleanup
	chat := manager.chats[chatID]
	if idleDays < 1 || idleDays != cleanup.InactiveDays && idleDays != cleanup.LeftDays {
		manager.mu.Unlock()
		return Err("forbidden", "idle_days does not match sandbox.cleanup")
	}
	if chat == nil {
		manager.mu.Unlock()
		return Err("not_found", "chat volume not found")
	}
	used := manager.lastUsed(chat)
	manager.mu.Unlock()
	if manager.now().Sub(used) < time.Duration(idleDays)*24*time.Hour {
		return Err("busy", "the VM was used recently")
	}
	return manager.wipe(ctx, chatID, used)
}
