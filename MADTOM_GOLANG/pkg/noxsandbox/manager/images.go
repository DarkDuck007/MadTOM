package manager

import (
	"log"
	"os"
	"path/filepath"
	"slices"
	"strconv"
	"strings"
	"time"

	"github.com/DarkDuck007/madtom/pkg/noxsandbox/image"
)

// newerImage compares versions like 2026.12.25-2 by date, then by build number.
func newerImage(a, b string) int {
	dateA, numberA, _ := strings.Cut(a, "-")
	dateB, numberB, _ := strings.Cut(b, "-")
	if order := strings.Compare(dateA, dateB); order != 0 {
		return order
	}
	x, _ := strconv.Atoi(numberA)
	y, _ := strconv.Atoi(numberB)
	return x - y
}

// oldImages lists the versions to delete: older than the current one, not among the keep newest working images
// (the current one counts), and not used by a VM or a hibernated snapshot. Newer versions may still be building.
func oldImages(versions []string, current string, keep int, works func(string) bool, used map[string]int) []string {
	var old []string
	for _, version := range versions {
		if image.ValidVersion(version) && newerImage(version, current) < 0 {
			old = append(old, version)
		}
	}
	slices.SortFunc(old, func(a, b string) int { return newerImage(b, a) })
	keep--
	var remove []string
	for _, version := range old {
		if keep > 0 && works(version) {
			keep--
		} else if used[version] == 0 {
			remove = append(remove, version)
		}
	}
	return remove
}

// pruneImages deletes old images and their pool snapshots, once an hour (sandbox.keep_images, 0 = never).
func (manager *Manager) pruneImages() {
	keep, now := manager.Config().Sandbox.KeepImages, manager.now()
	if keep == 0 || now.Sub(manager.lastPrune) < time.Hour {
		return
	}
	manager.lastPrune = now
	entries, err := os.ReadDir(manager.host.ImagesDir)
	status := manager.ImageStatus()
	if err != nil || status.CurrentVersion == "" {
		return
	}
	var versions []string
	for _, entry := range entries {
		if entry.IsDir() {
			versions = append(versions, entry.Name())
		}
	}
	works := func(version string) bool {
		_, err := os.Stat(filepath.Join(manager.host.ImagesDir, version, "approved-packages.json"))
		return err == nil // written after the smoke test
	}
	for _, version := range oldImages(versions, status.CurrentVersion, keep, works, status.VersionsInUse) {
		for _, dir := range []string{filepath.Join(manager.host.StateDir, "pools", version), filepath.Join(manager.host.ImagesDir, version)} {
			if err := os.RemoveAll(dir); err != nil {
				log.Printf("nox-sandbox: delete old image %s: %v", version, err)
			}
		}
		log.Printf("nox-sandbox: deleted old image %s", version)
	}
}
