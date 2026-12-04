package manager

import (
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"sync"

	"github.com/DarkDuck007/madtom/pkg/noxsandbox/config"
)

// ChatLimits overrides individual configuration values. A nil field inherits
// the configured limit and a zero value means unlimited.
type ChatLimits struct {
	DailyCPUSeconds   *int `json:"daily_cpu_seconds,omitempty"`
	MaxBackgroundJobs *int `json:"max_background_jobs,omitempty"`
	SnapshotQuotaMB   *int `json:"snapshot_quota_mb,omitempty"`
}

type limitStore struct {
	mu    sync.RWMutex
	path  string
	chats map[int64]ChatLimits
}

func (store *limitStore) load(path string) error {
	store.mu.Lock()
	defer store.mu.Unlock()
	store.path = path
	store.chats = make(map[int64]ChatLimits)
	data, err := os.ReadFile(path)
	if errors.Is(err, os.ErrNotExist) {
		return nil
	}
	if err != nil {
		return err
	}
	var chats map[int64]ChatLimits
	if err := json.Unmarshal(data, &chats); err != nil {
		return err
	}
	if chats == nil {
		return errors.New("expected a JSON object of chat limits")
	}
	if err := validateLimits(chats); err != nil {
		return err
	}
	store.chats = chats
	return nil
}

func validateLimits(chats map[int64]ChatLimits) error {
	for id, limits := range chats {
		if id == 0 {
			return Err("bad_request", "invalid chat_id")
		}
		for _, field := range []struct {
			name  string
			value *int
		}{
			{"daily_cpu_seconds", limits.DailyCPUSeconds},
			{"max_background_jobs", limits.MaxBackgroundJobs},
			{"snapshot_quota_mb", limits.SnapshotQuotaMB},
		} {
			if field.value != nil && *field.value < 0 {
				return Err("bad_request", fmt.Sprintf("%s for chat %d must be non-negative", field.name, id))
			}
		}
	}
	return nil
}

func cloneLimits(chats map[int64]ChatLimits) map[int64]ChatLimits {
	clone := make(map[int64]ChatLimits, len(chats))
	copyInt := func(value *int) *int {
		if value == nil {
			return nil
		}
		copied := *value
		return &copied
	}
	for id, limits := range chats {
		clone[id] = ChatLimits{
			DailyCPUSeconds:   copyInt(limits.DailyCPUSeconds),
			MaxBackgroundJobs: copyInt(limits.MaxBackgroundJobs),
			SnapshotQuotaMB:   copyInt(limits.SnapshotQuotaMB),
		}
	}
	return clone
}

// SetLimits replaces the runtime overrides after persisting the new set.
func (manager *Manager) SetLimits(chats map[int64]ChatLimits) error {
	next := cloneLimits(chats)
	if err := validateLimits(next); err != nil {
		return err
	}
	store := &manager.limits
	store.mu.Lock()
	defer store.mu.Unlock()
	if err := writeJSON(store.path, next); err != nil {
		return err
	}
	store.chats = next
	return nil
}

// Limits returns a copy of the runtime overrides.
func (manager *Manager) Limits() map[int64]ChatLimits {
	store := &manager.limits
	store.mu.RLock()
	defer store.mu.RUnlock()
	return cloneLimits(store.chats)
}

func (manager *Manager) effectiveLimits(chatID int64, cfg config.Sandbox) (cpuSeconds, bgJobs, snapshotMB int) {
	store := &manager.limits
	store.mu.RLock()
	limits := store.chats[chatID]
	store.mu.RUnlock()

	cpuSeconds, bgJobs, snapshotMB = cfg.DailyCPUSecondsPerChat, cfg.MaxBackgroundJobsPerChat, cfg.SnapshotQuotaMBPerChat
	if limits.DailyCPUSeconds != nil {
		cpuSeconds = *limits.DailyCPUSeconds
	}
	if limits.MaxBackgroundJobs != nil {
		bgJobs = *limits.MaxBackgroundJobs
	}
	if limits.SnapshotQuotaMB != nil {
		snapshotMB = *limits.SnapshotQuotaMB
	}
	return cpuSeconds, bgJobs, snapshotMB
}
