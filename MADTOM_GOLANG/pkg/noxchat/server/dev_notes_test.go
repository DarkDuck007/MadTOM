package server

import (
	"testing"

	madtomv1 "github.com/DarkDuck007/madtom/pkg/proto/v1"
)

func TestDevNoteRequestsUsePythonFieldNames(t *testing.T) {
	list := tipKeys(t, &madtomv1.NoxListDevNotesRequest{Status: "open", Limit: 20, BeforeId: 99, ChatId: -100123})
	if list["status"] != "open" || list["limit"] != float64(20) || list["before_id"] != float64(99) ||
		list["chat_id"] != float64(-100123) {
		t.Fatalf("list request payload: %v", list)
	}
	act := tipKeys(t, &madtomv1.NoxDevNoteActionRequest{Id: 7, Action: "reply", Text: "fixed", Mode: "wake", Close: true})
	if act["id"] != float64(7) || act["action"] != "reply" || act["text"] != "fixed" || act["mode"] != "wake" ||
		act["close"] != true {
		t.Fatalf("action request payload: %v", act)
	}
}

func TestDevNotesDecodeFromPythonShape(t *testing.T) {
	var resp madtomv1.NoxListDevNotesResponse
	decodeInto(t, `{"notes": [{
		"id": 7, "created_at": "2026-12-02T03:00:00Z", "updated_at": "2026-12-02T03:05:00Z",
		"chat_id": -1003920939724, "chat_title": "Group", "chat_type": "supergroup",
		"requester_user_id": 4242, "requester_name": "Sara", "requester_username": "sara",
		"reason": "bug", "text": "edit_message fails on captions", "status": "received",
		"telegram_sent": true, "telegram_error": "",
		"replies": [{"id": 3, "created_at": "2026-12-02T03:05:00Z", "text": "fixed", "mode": "context", "delivered_at": ""}]
	}], "next_before_id": 7, "open_count": 2, "received_count": 1, "closed_count": 5}`, &resp)
	if len(resp.Notes) != 1 || resp.NextBeforeId != 7 || resp.OpenCount != 2 || resp.ReceivedCount != 1 || resp.ClosedCount != 5 {
		t.Fatalf("list decoded wrong: %+v", &resp)
	}
	n := resp.Notes[0]
	if n.Id != 7 || n.ChatId != -1003920939724 || n.RequesterUserId != 4242 || n.Reason != "bug" || n.Status != "received" ||
		!n.TelegramSent || len(n.Replies) != 1 || n.Replies[0].Mode != "context" || n.Replies[0].Text != "fixed" {
		t.Fatalf("note decoded wrong: %+v", n)
	}

	var act madtomv1.NoxDevNoteActionResponse
	decodeInto(t, `{"ok": true, "note": {"id": 7, "status": "closed"}}`, &act)
	if !act.Ok || act.Note == nil || act.Note.Status != "closed" {
		t.Fatalf("action decoded wrong: %+v", &act)
	}
}
