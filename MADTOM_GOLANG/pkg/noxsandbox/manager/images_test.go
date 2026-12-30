package manager

import (
	"context"
	"os"
	"path/filepath"
	"reflect"
	"testing"
	"time"

	"github.com/DarkDuck007/madtom/pkg/noxsandbox/config"
)

func TestOldImages(t *testing.T) {
	versions := []string{"2026.11.20-2", "2026.11.20-10", "2026.11.20-9", "2026.12.01-1", "2026.12.02-1", "2026.12.02-2", "junk", ".current-x"}
	works := func(v string) bool { return v != "2026.12.01-1" } // a failed build
	for name, c := range map[string]struct {
		current string
		keep    int
		used    map[string]int
		want    []string
	}{
		"current and one":  {"2026.12.02-1", 2, nil, []string{"2026.12.01-1", "2026.11.20-9", "2026.11.20-2"}},
		"used stays":       {"2026.12.02-1", 2, map[string]int{"2026.11.20-2": 1}, []string{"2026.12.01-1", "2026.11.20-9"}},
		"fewer than kept":  {"2026.11.20-9", 5, nil, nil},
		"newer is a build": {"2026.11.20-2", 2, nil, nil},
	} {
		if got := oldImages(versions, c.current, c.keep, works, c.used); !reflect.DeepEqual(got, c.want) {
			t.Errorf("%s: %v, want %v", name, got, c.want)
		}
	}
}

func TestPruneImages(t *testing.T) {
	h := newHarness(t, func(sb *config.Sandbox) { sb.KeepImages = 2 })
	h.exec(t, 5, "v = 1") // runs on 2026.11.20-1
	if err := h.m.Action(context.Background(), 5, "hibernate"); err != nil {
		t.Fatal(err)
	}
	pools := filepath.Join(h.cfg.Host.StateDir, "pools")
	for _, version := range []string{"2026.11.19-1", "2026.11.21-1", "2026.11.22-1"} {
		for _, dir := range []string{filepath.Join(h.images, version), filepath.Join(pools, version)} {
			if err := os.MkdirAll(dir, 0o755); err != nil {
				t.Fatal(err)
			}
		}
	}
	for _, version := range []string{"2026.11.20-2", "2026.11.21-1"} {
		if err := os.WriteFile(filepath.Join(h.images, version, "approved-packages.json"), []byte("{}"), 0o644); err != nil {
			t.Fatal(err)
		}
	}
	link := filepath.Join(h.images, "current")
	if err := os.Remove(link); err != nil {
		t.Fatal(err)
	}
	if err := os.Symlink("2026.11.22-1", link); err != nil {
		t.Fatal(err)
	}
	left := func(dir string) (names []string) {
		entries, err := os.ReadDir(dir)
		if err != nil {
			t.Fatal(err)
		}
		for _, entry := range entries {
			names = append(names, entry.Name())
		}
		return names
	}
	h.m.pruneImages()
	if got, want := left(h.images), []string{"2026.11.20-1", "2026.11.21-1", "2026.11.22-1", "current"}; !reflect.DeepEqual(got, want) {
		t.Fatalf("images %v, want %v", got, want)
	}
	if got, want := left(pools), []string{"2026.11.21-1", "2026.11.22-1"}; !reflect.DeepEqual(got, want) {
		t.Fatalf("pools %v, want %v", got, want)
	}
	if r := h.exec(t, 5, "v"); repr(r) != "1" {
		t.Fatalf("the hibernated VM lost its image: %+v", r)
	}
	// its snapshot is gone after a restart; the image goes with the next hourly round
	if err := h.m.Action(context.Background(), 5, "restart"); err != nil {
		t.Fatal(err)
	}
	h.m.pruneImages()
	if len(left(h.images)) != 4 {
		t.Fatal("pruned twice within an hour")
	}
	h.clock.Advance(time.Hour)
	h.m.pruneImages()
	if got, want := left(h.images), []string{"2026.11.21-1", "2026.11.22-1", "current"}; !reflect.DeepEqual(got, want) {
		t.Fatalf("images %v, want %v", got, want)
	}
}

func TestImagesAreKeptByDefault(t *testing.T) {
	h := newHarness(t, nil)
	h.m.pruneImages()
	if _, err := os.Stat(filepath.Join(h.images, "2026.11.20-2")); err != nil || config.Defaults().KeepImages != 0 {
		t.Fatal(err)
	}
}
