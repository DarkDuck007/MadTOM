package manager

import (
	"bytes"
	"context"
	"crypto/rand"
	"errors"
	"io"
	"os"
	"strings"
	"testing"
	"time"

	"github.com/DarkDuck007/madtom/pkg/noxsandbox/config"
)

func code(err error) string {
	var service *Error
	if errors.As(err, &service) {
		return service.Code
	}
	return ""
}

func fileNames(h *harness, chat int64) []string {
	var names []string
	for name := range h.fake.Volumes[h.m.volume(chat)].Files {
		names = append(names, name)
	}
	return names
}

func newTransferHarness(t *testing.T, tweak func(*config.Sandbox)) *harness {
	h := newHarness(t, tweak)
	h.cfg.Host.Ceilings.MaxFrameBytes = 64 << 10 // chunks of ~42 KB
	h.m.host.Ceilings.MaxFrameBytes = 64 << 10
	h.start(t)
	return h
}

func TestLargeFilesRoundTripThroughTheVM(t *testing.T) {
	h := newTransferHarness(t, nil)
	ctx := context.Background()
	for _, size := range []int{0, 1, 300_000} {
		data := make([]byte, size)
		rand.Read(data)
		path, err := h.m.PutFile(ctx, 7, "in.zip", int64(size), bytes.NewReader(data))
		if err != nil || path != "/data/inbox/in.zip" {
			t.Fatalf("put %d: %q %v", size, path, err)
		}
		var out bytes.Buffer
		var announced int64
		if err := h.m.GetFile(ctx, 7, path, func(n int64) io.Writer { announced = n; return &out }); err != nil {
			t.Fatalf("get %d: %v", size, err)
		}
		if announced != int64(size) || !bytes.Equal(out.Bytes(), data) {
			t.Fatalf("size %d came back as %d announced, %d bytes", size, announced, out.Len())
		}
	}
	if names := fileNames(h, 7); len(names) != 1 {
		t.Fatalf("temp files left behind: %v", names)
	}
}

func TestPutFileRefusals(t *testing.T) {
	h := newTransferHarness(t, func(sb *config.Sandbox) { sb.MaxFileBytes = 1000 })
	ctx := context.Background()
	for name, c := range map[string]struct {
		name string
		size int64
		body string
		want string
	}{
		"path":  {"a/b", 1, "x", "bad_request"},
		"dots":  {"..", 1, "x", "bad_request"},
		"large": {"f", 1001, "", "too_large"},
		"short": {"f", 100, "x", "bad_request"},
	} {
		if _, err := h.m.PutFile(ctx, 7, c.name, c.size, strings.NewReader(c.body)); code(err) != c.want {
			t.Errorf("%s: %v, want %s", name, err, c.want)
		}
	}
	if names := fileNames(h, 7); len(names) != 0 {
		t.Fatalf("a failed upload left %v", names)
	}
	h.fake.DiskFree = 10
	if _, err := h.m.PutFile(ctx, 7, "f", 11, strings.NewReader("hello world")); code(err) != "disk_quota" {
		t.Errorf("full guest disk: %v", err)
	}
	h.fake.OldImage = true
	if _, err := h.m.PutFile(ctx, 7, "f", 1, strings.NewReader("x")); code(err) != "old_image" {
		t.Errorf("old image: %v", err)
	}
	h.m.cfg.Sandbox.DiskWatermarkPercent = 0
	if _, err := h.m.PutFile(ctx, 7, "f", 1, strings.NewReader("x")); code(err) != "capacity" {
		t.Errorf("full host disk: %v", err)
	}
	if h.m.transfers != 0 || h.m.chats[7].active != 0 {
		t.Fatalf("leaked: transfers %d, active %d", h.m.transfers, h.m.chats[7].active)
	}
}

type slowWriter struct{ write func([]byte) (int, error) }

func (w slowWriter) Write(b []byte) (int, error) { return w.write(b) }

func TestGetFileRefusals(t *testing.T) {
	h := newTransferHarness(t, func(sb *config.Sandbox) { sb.MaxFileBytes = 200_000; sb.MaxFileTransfers = 1 })
	ctx := context.Background()
	h.exec(t, 7, "write:/data/a.txt:x;write:/data/a.exe:x;write:/data/a.png:x")
	get := func(path string) string {
		return code(h.m.GetFile(ctx, 7, path, func(int64) io.Writer { t.Fatalf("%s was started", path); return nil }))
	}
	h.fake.Running()[0].SetFile("/data/huge.zip", make([]byte, 200_001))
	for path, want := range map[string]string{"/etc/x.txt": "bad_request", "/data/a.exe": "forbidden",
		"/data/a.png": "forbidden", "/data/none.txt": "not_found", "/data/huge.zip": "too_large"} {
		if got := get(path); got != want {
			t.Errorf("%s: %q, want %q", path, got, want)
		}
	}
	// A file that changes between two chunks, and a second transfer while max_file_transfers is 1.
	h.fake.Running()[0].SetFile("/data/b.zip", make([]byte, 100_000))
	err := h.m.GetFile(ctx, 7, "/data/b.zip", func(int64) io.Writer {
		return slowWriter{func(b []byte) (int, error) {
			if got := get("/data/a.txt"); got != "capacity" {
				t.Errorf("second transfer: %q", got)
			}
			volume := h.fake.Volumes[h.m.volume(7)]
			volume.MTime++
			return len(b), nil
		}}
	})
	if code(err) != "busy" {
		t.Errorf("changed file: %v", err)
	}
}

func TestExpireWipesOnlyIdleVMs(t *testing.T) {
	h := newHarness(t, func(sb *config.Sandbox) { sb.Cleanup.InactiveDays, sb.Cleanup.LeftDays = 14, 7 })
	h.start(t)
	ctx := context.Background()
	h.exec(t, 7, "write:/data/a.txt:x")
	h.exec(t, 8, "write:/data/a.txt:x")
	day := 24 * time.Hour
	h.clock.Advance(7*day - time.Minute)
	if err := h.m.Expire(ctx, 7, 7); code(err) != "busy" {
		t.Fatalf("a VM used within a week: %v", err)
	}
	h.exec(t, 8, "print:hi")
	h.clock.Advance(time.Minute)
	for _, days := range []int{0, -1, 1, 6} {
		if err := h.m.Expire(ctx, 7, days); code(err) != "forbidden" {
			t.Fatalf("%d days is not a configured age: %v", days, err)
		}
	}
	if err := h.m.Expire(ctx, 7, 14); code(err) != "busy" {
		t.Fatalf("not idle for 14 days: %v", err)
	}
	if err := os.MkdirAll(h.m.backupDir(7), 0o700); err != nil {
		t.Fatal(err)
	}
	if err := h.m.Expire(ctx, 7, 7); err != nil {
		t.Fatal(err)
	}
	for _, dir := range []string{h.m.chatDir(7), h.m.backupDir(7)} {
		if _, err := os.Stat(dir); !os.IsNotExist(err) {
			t.Fatalf("%s survived: %v", dir, err)
		}
	}
	if err := h.m.Expire(ctx, 8, 7); code(err) != "busy" {
		t.Fatalf("the other chat was used: %v", err)
	}
	if err := h.m.Expire(ctx, 99, 7); code(err) != "not_found" {
		t.Fatalf("unknown chat: %v", err)
	}
}
