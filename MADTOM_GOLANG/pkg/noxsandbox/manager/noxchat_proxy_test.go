package manager

import (
	"bufio"
	"context"
	"fmt"
	"io"
	"net"
	"net/http"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"github.com/DarkDuck007/madtom/pkg/noxsandbox/config"
	"github.com/DarkDuck007/madtom/pkg/noxsandbox/internal/fakevm"
	"github.com/DarkDuck007/madtom/pkg/noxsandbox/vmm"
)

func noxChatManager(t *testing.T, handler http.Handler) *Manager {
	t.Helper()
	dir := t.TempDir()
	socket := filepath.Join(dir, "nox.sock")
	listener, err := net.Listen("unix", socket)
	if err != nil {
		t.Fatal(err)
	}
	server := &http.Server{Handler: handler}
	go server.Serve(listener)
	t.Cleanup(func() { server.Close() })
	sandbox := config.Defaults()
	sandbox.Enabled = true
	manager, err := New(&config.Effective{Host: config.Host{StateDir: dir, NoxChatSocketPath: socket}, Sandbox: sandbox}, Options{Backend: fakevm.New()})
	if err != nil {
		t.Fatal(err)
	}
	return manager
}

func guestConn(t *testing.T, ctx context.Context, manager *Manager, spec vmm.Spec) (net.Conn, <-chan struct{}) {
	t.Helper()
	guest, host := net.Pipe()
	done := make(chan struct{})
	go func() { manager.HandleNoxChatConn(ctx, spec, host); close(done) }()
	t.Cleanup(func() { guest.Close() })
	return guest, done
}

func TestNoxChatProxyStampsTheChatAndStreams(t *testing.T) {
	release := make(chan struct{})
	manager := noxChatManager(t, http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		body, _ := io.ReadAll(r.Body)
		fmt.Fprintf(w, "%s|%s|%s\n", strings.Join(r.Header.Values(NoxChatIDHeader), ","), r.URL.Path, body)
		w.(http.Flusher).Flush()
		<-release
		fmt.Fprint(w, "end")
	}))
	guest, done := guestConn(t, context.Background(), manager, vmm.Spec{ID: "a", ChatID: -42, Role: vmm.RoleChat})
	guest.SetDeadline(time.Now().Add(5 * time.Second))
	fmt.Fprint(guest, "POST /mcp HTTP/1.1\r\nHost: x\r\nX-Nox-Chat-Id: 7\r\nx-nox-chat-id: 8\r\nContent-Length: 2\r\n\r\nhi")
	response, err := http.ReadResponse(bufio.NewReader(guest), nil)
	if err != nil {
		t.Fatal(err)
	}
	reader := bufio.NewReader(response.Body)
	line, err := reader.ReadString('\n') // arrives while the handler is still running
	if err != nil || line != "-42|/mcp|hi\n" {
		t.Fatalf("got %q, %v", line, err)
	}
	close(release)
	if rest, _ := io.ReadAll(reader); string(rest) != "end" {
		t.Fatalf("got %q", rest)
	}
	guest.Close()
	select {
	case <-done:
	case <-time.After(5 * time.Second):
		t.Fatal("handler still running after the guest left")
	}
}

func TestNoxChatProxyRefusesOtherRolesAndStopsWithTheVM(t *testing.T) {
	manager := noxChatManager(t, http.NotFoundHandler())
	for _, role := range []vmm.Role{vmm.RoleTemp, vmm.RolePre, vmm.RoleInspector} {
		_, done := guestConn(t, context.Background(), manager, vmm.Spec{ID: "b", ChatID: 1, Role: role})
		select {
		case <-done:
		case <-time.After(5 * time.Second):
			t.Fatalf("%s VM was served", role)
		}
		if manager.spec(role, 1, "v1", manager.Config().Sandbox).EnableNoxChat {
			t.Fatalf("%s VM gets the NoxChat port", role)
		}
	}
	if !manager.spec(vmm.RoleChat, 1, "v1", manager.Config().Sandbox).EnableNoxChat {
		t.Fatal("chat VM has no NoxChat port")
	}
	ctx, cancel := context.WithCancel(context.Background())
	_, done := guestConn(t, ctx, manager, vmm.Spec{ID: "c", ChatID: 1, Role: vmm.RoleChat})
	cancel()
	select {
	case <-done:
	case <-time.After(5 * time.Second):
		t.Fatal("connection outlived its VM")
	}
}
