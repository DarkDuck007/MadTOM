package firecracker

import (
	"context"
	"fmt"
	"net"
	"os"
	"path/filepath"

	"github.com/DarkDuck007/madtom/pkg/noxsandbox/config"
	"github.com/DarkDuck007/madtom/pkg/noxsandbox/vmm"
)

// guestListeners are the host ends of the vsock ports a guest may connect to. Firecracker maps a guest connection
// to host port N onto the Unix socket v_N beside the VM's own vsock socket.
type guestListeners struct {
	ports  []guestPort
	cancel context.CancelFunc
}

type guestPort struct {
	net.Listener
	handler vmm.GuestHandler
}

func (backend *Backend) listenGuests(spec vmm.Spec, dir string, uid int) (*guestListeners, error) {
	guests := &guestListeners{}
	host := backend.host
	add := func(name string, port, fallback uint32, handler vmm.GuestHandler) error {
		if port == 0 {
			port = fallback
		}
		path := filepath.Join(dir, fmt.Sprintf("v_%d", port))
		listener, err := net.Listen("unix", path)
		if err != nil {
			return fmt.Errorf("listen %s vsock: %w", name, err)
		}
		guests.ports = append(guests.ports, guestPort{listener, handler})
		if err := os.Chown(path, uid, uid); err != nil {
			return fmt.Errorf("chown %s vsock: %w", name, err)
		}
		if err := os.Chmod(path, 0600); err != nil {
			return fmt.Errorf("chmod %s vsock: %w", name, err)
		}
		return nil
	}
	var err error
	if spec.EnableTTS && backend.ttsHandler != nil && host.TTSSocketPath != "" && (spec.Role == vmm.RoleChat || spec.Role == vmm.RoleTemp) {
		err = add("tts", host.TTSVsockPort, config.DefaultTTSVsockPort, backend.ttsHandler)
	}
	if err == nil && spec.EnableNoxChat && backend.noxHandler != nil && host.NoxChatSocketPath != "" && spec.Role == vmm.RoleChat {
		err = add("noxchat", host.NoxChatVsockPort, config.DefaultNoxChatPort, backend.noxHandler)
	}
	if err != nil {
		guests.close()
		return nil, err
	}
	return guests, nil
}

func (guests *guestListeners) serve(spec vmm.Spec) {
	ctx, cancel := context.WithCancel(context.Background())
	guests.cancel = cancel
	for _, port := range guests.ports {
		go func() {
			for {
				conn, err := port.Accept()
				if err != nil {
					return
				}
				go port.handler(ctx, spec, conn)
			}
		}()
	}
}

func (guests *guestListeners) close() {
	if guests == nil {
		return
	}
	if guests.cancel != nil {
		guests.cancel()
	}
	for _, port := range guests.ports {
		_ = port.Close()
	}
}
