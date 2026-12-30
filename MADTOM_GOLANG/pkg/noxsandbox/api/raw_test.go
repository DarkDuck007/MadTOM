package api

import (
	"bytes"
	"crypto/rand"
	"io"
	"net/http"
	"os"
	"strings"
	"testing"
)

func TestRawFilesOverHTTP(t *testing.T) {
	const frame = 64 << 10
	sock, _ := serve(t, []uint32{uint32(os.Getuid())}, frame)
	http1 := client(sock)
	data := make([]byte, 20*frame) // far over the JSON body limit
	rand.Read(data)
	put := func(name string, body io.Reader) *http.Response {
		request, _ := http.NewRequest(http.MethodPut, "http://x/v1/chats/7/files/raw?name="+name, body)
		response, err := http1.Do(request)
		if err != nil {
			t.Fatal(err)
		}
		return response
	}
	response := put("big.zip", bytes.NewReader(data))
	if reply, _ := io.ReadAll(response.Body); response.StatusCode != 200 || !strings.Contains(string(reply), `"/data/inbox/big.zip"`) {
		t.Fatalf("%d %s", response.StatusCode, reply)
	}
	response, err := http1.Get("http://x/v1/chats/7/files/raw?path=/data/inbox/big.zip")
	if err != nil {
		t.Fatal(err)
	}
	if got, err := io.ReadAll(response.Body); err != nil || response.ContentLength != int64(len(data)) || !bytes.Equal(got, data) {
		t.Fatalf("%v: %d of %d bytes", err, len(got), response.ContentLength)
	}
	// Errors are JSON with the usual codes, and the connection stays usable.
	for want, response := range map[int]*http.Response{
		400: put("..", strings.NewReader("x")),
		404: must(http1.Get("http://x/v1/chats/7/files/raw?path=/data/none.zip")),
		403: must(http1.Get("http://x/v1/chats/7/files/raw?path=/data/a.png")),
	} {
		reply, _ := io.ReadAll(response.Body)
		if response.StatusCode != want || !strings.Contains(string(reply), `"error"`) {
			t.Errorf("want %d, got %d %s", want, response.StatusCode, reply)
		}
	}
	// A chunked request has no announced size.
	if response := put("x.zip", io.MultiReader(strings.NewReader("x"))); response.StatusCode != 400 {
		t.Errorf("no Content-Length: %d", response.StatusCode)
	}
	// Expiry has no root requirement, but is off by default.
	response = must(http1.Post("http://x/v1/chats/7/expire", "application/json", strings.NewReader(`{"idle_days":7}`)))
	if response.StatusCode != 403 {
		t.Errorf("expire while cleanup is off: %d", response.StatusCode)
	}
}

func must(response *http.Response, err error) *http.Response {
	if err != nil {
		panic(err)
	}
	return response
}
