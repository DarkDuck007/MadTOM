package manager

import (
	"context"
	"log"
	"net"
	"net/http"
	"net/http/httputil"
	"strconv"
	"sync"
	"time"

	"github.com/DarkDuck007/madtom/pkg/noxsandbox/vmm"
)

// NoxChatIDHeader names the VM's chat to NoxChat. Only this proxy sets it; a guest's own value is dropped.
const NoxChatIDHeader = "X-Nox-Chat-Id"

// Connections one VM may hold open to NoxChat: the model stream, long polls and a few parallel tool calls.
const maxNoxChatConns = 32

var (
	noxConnsMu sync.Mutex
	noxConns   = map[string]int{}
)

func takeNoxChatConn(vmID string) bool {
	noxConnsMu.Lock()
	defer noxConnsMu.Unlock()
	if noxConns[vmID] >= maxNoxChatConns {
		return false
	}
	noxConns[vmID]++
	return true
}

func dropNoxChatConn(vmID string) {
	noxConnsMu.Lock()
	defer noxConnsMu.Unlock()
	if noxConns[vmID]--; noxConns[vmID] <= 0 {
		delete(noxConns, vmID)
	}
}

// oneConn is a listener that yields a single accepted connection, so net/http can serve it.
type oneConn struct {
	conn net.Conn
	once sync.Once
	done chan struct{}
}

func (listener *oneConn) Accept() (conn net.Conn, err error) {
	listener.once.Do(func() { conn = listener.conn })
	if conn != nil {
		return conn, nil
	}
	<-listener.done
	return nil, net.ErrClosed
}
func (listener *oneConn) Close() error   { return nil }
func (listener *oneConn) Addr() net.Addr { return listener.conn.LocalAddr() }

// HandleNoxChatConn serves one guest connection (HTTP/1.1) and forwards its requests to NoxChat's agent-mode socket,
// stamped with the VM's chat id. NoxChat decides what a chat may do; without an open session it refuses everything.
func (manager *Manager) HandleNoxChatConn(ctx context.Context, spec vmm.Spec, conn net.Conn) {
	defer conn.Close()
	socket := manager.host.NoxChatSocketPath
	if spec.Role != vmm.RoleChat || spec.ChatID == 0 || socket == "" || !takeNoxChatConn(spec.ID) {
		return
	}
	defer dropNoxChatConn(spec.ID)
	limit := int64(manager.host.Ceilings.MaxFrameBytes)
	if limit <= 0 {
		limit = 128 << 20
	}
	transport := &http.Transport{DialContext: func(ctx context.Context, _, _ string) (net.Conn, error) {
		return (&net.Dialer{}).DialContext(ctx, "unix", socket)
	}}
	defer transport.CloseIdleConnections()
	proxy := &httputil.ReverseProxy{
		Transport:     transport,
		FlushInterval: -1, // model streams and events go through as they arrive
		Rewrite: func(request *httputil.ProxyRequest) {
			request.Out.URL.Scheme, request.Out.URL.Host, request.Out.Host = "http", "noxchat", "noxchat"
			request.Out.Header.Set(NoxChatIDHeader, strconv.FormatInt(spec.ChatID, 10))
		},
		ErrorHandler: func(writer http.ResponseWriter, _ *http.Request, err error) {
			log.Printf("nox-sandbox: noxchat proxy: %v", err)
			writer.WriteHeader(http.StatusBadGateway)
		},
	}
	listener := &oneConn{conn: conn, done: make(chan struct{})}
	server := &http.Server{
		ReadHeaderTimeout: 30 * time.Second,
		IdleTimeout:       2 * time.Minute,
		MaxHeaderBytes:    64 << 10,
		Handler: http.HandlerFunc(func(writer http.ResponseWriter, request *http.Request) {
			request.Body = http.MaxBytesReader(writer, request.Body, limit)
			proxy.ServeHTTP(writer, request)
		}),
	}
	var once sync.Once
	stop := func() { once.Do(func() { close(listener.done) }) }
	server.ConnState = func(_ net.Conn, state http.ConnState) {
		if state == http.StateClosed || state == http.StateHijacked {
			stop()
		}
	}
	defer context.AfterFunc(ctx, func() { _ = conn.Close(); stop() })()
	_ = server.Serve(listener)
}
