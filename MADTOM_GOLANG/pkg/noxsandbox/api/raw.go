package api

import (
	"errors"
	"io"
	"log"
	"net/http"
	"strconv"
	"time"

	"github.com/DarkDuck007/madtom/pkg/noxsandbox/manager"
)

// errStreamed: the handler has already written its response.
var errStreamed = errors.New("response already written")

// A transfer may take minutes, so the deadline moves with it: only a stalled peer is dropped.
const stallTimeout = time.Minute

type steadyReader struct {
	body io.Reader
	conn *http.ResponseController
}

func (reader steadyReader) Read(data []byte) (int, error) {
	_ = reader.conn.SetReadDeadline(time.Now().Add(stallTimeout))
	return reader.body.Read(data)
}

type steadyWriter struct {
	http.ResponseWriter
	conn *http.ResponseController
}

func (writer steadyWriter) Write(data []byte) (int, error) {
	_ = writer.conn.SetWriteDeadline(time.Now().Add(stallTimeout))
	return writer.ResponseWriter.Write(data)
}

// putFile streams the request body to /data/inbox/<name> in the chat VM.
func (handler *handler) putFile(writer http.ResponseWriter, request *http.Request, id int64) (any, error) {
	if request.ContentLength < 0 {
		return nil, manager.Err("bad_request", "Content-Length is required")
	}
	body := steadyReader{request.Body, http.NewResponseController(writer)}
	path, err := handler.manager.PutFile(request.Context(), id, request.URL.Query().Get("name"), request.ContentLength, body)
	if err != nil {
		return nil, err
	}
	return object{"ok": true, "path": path, "size": request.ContentLength}, nil
}

// getFile streams a file of the chat VM. A failure after the first byte cuts the connection, so the client sees a
// body shorter than Content-Length.
func (handler *handler) getFile(writer http.ResponseWriter, request *http.Request, id int64) error {
	started := false
	err := handler.manager.GetFile(request.Context(), id, request.URL.Query().Get("path"), func(size int64) io.Writer {
		started = true
		writer.Header().Set("Content-Type", "application/octet-stream")
		writer.Header().Set("Content-Length", strconv.FormatInt(size, 10))
		return steadyWriter{writer, http.NewResponseController(writer)}
	})
	if err != nil && started {
		log.Printf("nox-sandbox: send file of chat %d: %v", id, err)
		panic(http.ErrAbortHandler)
	}
	if err != nil {
		return err
	}
	return errStreamed
}
