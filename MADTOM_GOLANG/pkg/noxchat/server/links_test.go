package server

import (
	"testing"

	madtomv1 "github.com/DarkDuck007/madtom/pkg/proto/v1"
)

func TestChatLinksUsePythonFieldNames(t *testing.T) {
	act := tipKeys(t, &madtomv1.NoxChatLinkActionRequest{Id: 3, Action: "unlink"})
	if act["id"] != float64(3) || act["action"] != "unlink" {
		t.Fatalf("action request payload: %v", act)
	}
	var resp madtomv1.NoxListChatLinksResponse
	decodeInto(t, `{"messengers": [{"name": "telegram", "state": "on", "username": "noxbot"}, {"name": "bale", "state": "off", "username": ""}],
		"links_enabled": true, "can_merge": true, "links": [{"id": 3, "kind": "dm", "mode": "merge",
		"telegram_chat_id": 555000, "telegram_name": "Sara", "bale_chat_id": 4500000000000077, "bale_name": "Sara",
		"vm_home_chat_id": 4500000000000077, "vm_merging": true, "created_at": "2027-01-01T00:00:00Z",
		"created_by": 555000, "confirmed_by": 4500000000000077}]}`, &resp)
	if len(resp.Messengers) != 2 || resp.Messengers[1].State != "off" || !resp.LinksEnabled || !resp.CanMerge || len(resp.Links) != 1 {
		t.Fatalf("list decoded wrong: %+v", &resp)
	}
	l := resp.Links[0]
	if l.Id != 3 || l.BaleChatId != 4500000000000077 || l.VmHomeChatId != l.BaleChatId || !l.VmMerging || l.Mode != "merge" ||
		l.ConfirmedBy != 4500000000000077 || l.TelegramName != "Sara" {
		t.Fatalf("link decoded wrong: %+v", l)
	}
}
