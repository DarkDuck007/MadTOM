package server

import (
	"context"
	"testing"

	madtomv1 "github.com/DarkDuck007/madtom/pkg/proto/v1"
)

func TestValidateLabCall_AllowlistAndPayload(t *testing.T) {
	allowed := []string{
		"lab_info_score",
		"lab_segments_preview",
		"lab_membership",
		"lab_eval_status",
		"lab_scorer_info",
	}
	for _, m := range allowed {
		raw, err := validateLabCall(m, "")
		if err != nil {
			t.Fatalf("method %q with empty payload failed: %v", m, err)
		}
		if string(raw) != "{}" {
			t.Fatalf("method %q with empty payload = %q, want \"{}\"", m, string(raw))
		}

		raw, err = validateLabCall(m, `{"chat_id":-100555,"last_n":30}`)
		if err != nil {
			t.Fatalf("method %q with valid JSON failed: %v", m, err)
		}
		if string(raw) != `{"chat_id":-100555,"last_n":30}` {
			t.Fatalf("method %q payload mismatch: %q", m, string(raw))
		}
	}

	for _, badMethod := range []string{"", "lab_nope", "list_chats", "lab_info_score ", "LAB_INFO_SCORE"} {
		if _, err := validateLabCall(badMethod, "{}"); err == nil || err.Error() != "unknown lab method" {
			t.Fatalf("method %q: err = %v, want \"unknown lab method\"", badMethod, err)
		}
	}

	for _, badJSON := range []string{"{", "not json", `{"a":}`, "[1,2"} {
		if _, err := validateLabCall("lab_info_score", badJSON); err == nil {
			t.Fatalf("payload %q: expected error, got nil", badJSON)
		}
	}
}

func TestNoxLabCall_RejectsWithoutTouchingBridge(t *testing.T) {
	// Zero Server has nil bridgeClient: any attempt to forward would panic.
	s := &Server{}

	resp, err := s.NoxLabCall(context.Background(), &madtomv1.NoxLabCallRequest{
		Method:      "lab_secret_write",
		PayloadJson: "{}",
	})
	if err != nil {
		t.Fatalf("expected nil gRPC error for unknown method, got %v", err)
	}
	if resp.Error != "unknown lab method" || resp.ResultJson != "" {
		t.Fatalf("unexpected response for unknown method: %+v", resp)
	}

	resp, err = s.NoxLabCall(context.Background(), &madtomv1.NoxLabCallRequest{
		Method:      "lab_info_score",
		PayloadJson: "{broken",
	})
	if err != nil {
		t.Fatalf("expected nil gRPC error for invalid JSON, got %v", err)
	}
	if resp.Error == "" || resp.ResultJson != "" {
		t.Fatalf("unexpected response for invalid JSON: %+v", resp)
	}
}

func TestLabReplyError(t *testing.T) {
	if got := labReplyError([]byte(`{"ok":true,"present":false}`)); got != "" {
		t.Fatalf("ok=true got %q, want empty", got)
	}
	if got := labReplyError([]byte(`{"ok":false,"error":"Give text or chat_id"}`)); got != "Give text or chat_id" {
		t.Fatalf("ok=false got %q", got)
	}
	if got := labReplyError([]byte(`{"error":"no ok field"}`)); got != "" {
		t.Fatalf("missing ok field got %q, want empty", got)
	}
	if got := labReplyError([]byte(`not json`)); got != "" {
		t.Fatalf("non-json got %q, want empty", got)
	}
}
