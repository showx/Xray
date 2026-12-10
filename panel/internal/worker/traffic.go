package worker

import (
	"context"
	"database/sql"
	"errors"
	"log"
	"sync"
	"time"

	"xraypanel/internal/domain"
	"xraypanel/internal/node"
	"xraypanel/internal/store"
)

// Traffic coordinates periodic readings with configuration changes. Each node
// has one owner until the read or change has completed.
type Traffic struct {
	active sync.Map
}

func (t *Traffic) acquire(ctx context.Context, id int64, wait bool) func() {
	done := make(chan struct{})
	for ctx.Err() == nil {
		other, busy := t.active.LoadOrStore(id, done)
		if !busy {
			return func() {
				t.active.Delete(id)
				close(done)
			}
		}
		if !wait {
			return nil
		}
		select {
		case <-ctx.Done():
			return nil
		case <-other.(chan struct{}):
		}
	}
	return nil
}

// A core reports counters since process start. Only commit a complete sample
// from that core, so another core going offline cannot erase its last reading.
func collectNodeTraffic(ctx context.Context, db *store.Store, n domain.Node) {
	cores := make(map[string]bool, 2)
	for _, protocol := range n.Protocols {
		if protocol == "hysteria2" {
			cores[protocol] = true
		} else {
			cores["xray"] = true
		}
	}
	for core := range cores {
		if ctx.Err() != nil {
			return
		}
		observed := time.Now()
		task, cancel := context.WithTimeout(ctx, 12*time.Second)
		sample, err := node.ReadTraffic(task, n, core)
		cancel()
		if err == nil {
			err = db.RecordTraffic(n.ID, n.AppliedVersion, observed, sample)
		}
		if err != nil && ctx.Err() == nil && !errors.Is(err, store.ErrConflict) && !errors.Is(err, sql.ErrNoRows) {
			log.Printf("节点 #%d %s 流量采集失败: %v", n.ID, core, err)
		}
	}
}

// Record the current counters just before a managed change can restart a
// service. A failed sample must not block account revocations or node repairs.
func collectAppliedTraffic(ctx context.Context, db *store.Store, nodeID int64) {
	n, err := db.TrafficNode(nodeID)
	if err == nil {
		collectNodeTraffic(ctx, db, n)
	} else if !errors.Is(err, sql.ErrNoRows) {
		log.Printf("读取节点 #%d 的流量配置失败: %v", nodeID, err)
	}
}

func (t *Traffic) Run(ctx context.Context, db *store.Store) {
	ticker := time.NewTicker(time.Minute)
	defer ticker.Stop()
	for ctx.Err() == nil {
		nodes, err := db.TrafficNodes()
		if err != nil {
			log.Printf("读取流量采集节点失败: %v", err)
		} else {
			// Limit simultaneous SSH sessions while allowing healthy nodes to
			// make progress when another node is slow or offline.
			var wg sync.WaitGroup
			jobs := make(chan domain.Node)
			for range min(4, len(nodes)) {
				wg.Go(func() {
					for n := range jobs {
						if release := t.acquire(ctx, n.ID, false); release != nil {
							collectNodeTraffic(ctx, db, n)
							release()
						}
					}
				})
			}
			for _, n := range nodes {
				if ctx.Err() != nil {
					break
				}
				jobs <- n
			}
			close(jobs)
			wg.Wait()
		}
		select {
		case <-ctx.Done():
			return
		case <-ticker.C:
		}
	}
}
