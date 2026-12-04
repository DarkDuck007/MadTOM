package manager

import (
	"context"
	"os"
	"path/filepath"
	"testing"
	"time"

	"github.com/DarkDuck007/madtom/pkg/noxsandbox/config"
	"github.com/DarkDuck007/madtom/pkg/noxsandbox/vmm"
	"github.com/DarkDuck007/madtom/pkg/noxsandbox/internal/fakevm"
)

func intp(v int) *int { return &v }

func setCPU(h *harness, chat int64, seconds float64) {
	h.m.mu.Lock()
	defer h.m.mu.Unlock()
	c := h.m.chat(chat)
	c.meta.CPUDate = h.clock.Now().Format("2006-01-02")
	c.meta.CPUSeconds = seconds
}

func execErr(h *harness, chat int64) error {
	ctx, cancel := context.WithTimeout(context.Background(), 10*time.Second)
	defer cancel()
	_, err := h.m.Exec(ctx, ExecRequest{ChatID: chat, Code: "x = 1", Session: "main", Kind: "python", VM: vmm.RoleChat})
	return err
}

func TestChatLimitsOverrideCPUBudget(t *testing.T) {
	h := newHarness(t, func(s *config.Sandbox) { s.DailyCPUSecondsPerChat = 100 })
	h.start(t)
	h.exec(t, -1, "x = 1")
	h.exec(t, -2, "x = 1")
	h.exec(t, -3, "x = 1")
	if err := h.m.SetLimits(map[int64]ChatLimits{-2: {DailyCPUSeconds: intp(500)}, -3: {DailyCPUSeconds: intp(0)}}); err != nil {
		t.Fatal(err)
	}
	for _, chat := range []int64{-1, -2, -3} {
		setCPU(h, chat, 200)
	}
	if errCode(execErr(h, -1)) != "quota_exceeded" {
		t.Fatal("config budget not enforced on a chat without overrides")
	}
	if err := execErr(h, -2); err != nil {
		t.Fatalf("raised budget refused: %v", err)
	}
	setCPU(h, -3, 1e9)
	if err := execErr(h, -3); err != nil {
		t.Fatalf("0 = unlimited refused: %v", err)
	}
	if got := h.m.ChatInfo(-2).CPUBudgetSeconds; got != 500 {
		t.Fatalf("ChatInfo budget = %d, want 500", got)
	}
	if got := h.m.ChatInfo(-1).CPUBudgetSeconds; got != 100 {
		t.Fatalf("ChatInfo budget = %d, want config 100", got)
	}
	if got := h.m.ChatInfo(-3).CPUBudgetSeconds; got != 0 {
		t.Fatalf("ChatInfo budget = %d, want 0 (unlimited)", got)
	}
}

func TestChatLimitsBackgroundJobs(t *testing.T) {
	h := newHarness(t, func(s *config.Sandbox) { s.MaxBackgroundJobsPerChat = 1 })
	h.start(t)
	start := func(chat int64) error {
		_, err := h.m.StartJob(ExecRequest{ChatID: chat, Code: "sleep:3000", Session: "new", Kind: "python", VM: vmm.RoleChat})
		return err
	}
	if err := h.m.SetLimits(map[int64]ChatLimits{-9: {MaxBackgroundJobs: intp(3)}}); err != nil {
		t.Fatal(err)
	}
	if err := start(-8); err != nil {
		t.Fatal(err)
	}
	if start(-8) == nil {
		t.Fatal("config cap of 1 not enforced")
	}
	for i := 0; i < 3; i++ {
		if err := start(-9); err != nil {
			t.Fatalf("job %d refused under override 3: %v", i+1, err)
		}
	}
	if start(-9) == nil {
		t.Fatal("override cap of 3 not enforced")
	}
}

func TestChatLimitsValidateReplaceAndPersist(t *testing.T) {
	h := newHarness(t, nil)
	if h.m.SetLimits(map[int64]ChatLimits{-1: {DailyCPUSeconds: intp(-5)}}) == nil {
		t.Fatal("negative accepted")
	}
	if h.m.SetLimits(map[int64]ChatLimits{0: {DailyCPUSeconds: intp(5)}}) == nil {
		t.Fatal("chat 0 accepted")
	}
	if err := h.m.SetLimits(map[int64]ChatLimits{-1: {DailyCPUSeconds: intp(5)}, -2: {SnapshotQuotaMB: intp(64)}}); err != nil {
		t.Fatal(err)
	}
	if err := h.m.SetLimits(map[int64]ChatLimits{-2: {SnapshotQuotaMB: intp(32)}}); err != nil { // replaces the set
		t.Fatal(err)
	}
	got := h.m.Limits()
	if len(got) != 1 || got[-2].SnapshotQuotaMB == nil || *got[-2].SnapshotQuotaMB != 32 || got[-2].DailyCPUSeconds != nil {
		t.Fatalf("limits after replace: %+v", got)
	}
	m2, err := New(h.cfg, Options{Backend: fakevm.New(), Mkfs: func(string, int64) error { return nil }, Now: h.clock.Now})
	if err != nil {
		t.Fatal(err)
	}
	defer m2.Close(context.Background())
	if l := m2.Limits(); len(l) != 1 || *l[-2].SnapshotQuotaMB != 32 {
		t.Fatalf("not persisted: %+v", l)
	}
}

func TestChatLimitsCorruptFileDoesNotBlockStart(t *testing.T) {
	h := newHarness(t, nil)
	if err := h.m.SetLimits(map[int64]ChatLimits{-1: {DailyCPUSeconds: intp(5)}}); err != nil {
		t.Fatal(err)
	}
	var file string
	_ = filepath.Walk(h.cfg.Host.StateDir, func(p string, info os.FileInfo, err error) error {
		if err == nil && info.Name() == "limits.json" {
			file = p
		}
		return nil
	})
	if file == "" {
		t.Fatal("limits.json not written under the state dir")
	}
	if err := os.WriteFile(file, []byte("{not json"), 0o600); err != nil {
		t.Fatal(err)
	}
	m2, err := New(h.cfg, Options{Backend: fakevm.New(), Mkfs: func(string, int64) error { return nil }, Now: h.clock.Now})
	if err != nil {
		t.Fatalf("corrupt limits.json blocked start: %v", err)
	}
	defer m2.Close(context.Background())
	if len(m2.Limits()) != 0 {
		t.Fatal("corrupt file should mean no overrides")
	}
}
