// Package worker applies durable node jobs independently from HTTP requests.
package worker

import (
	"context"
	"database/sql"
	"errors"
	"fmt"
	"log"
	"time"

	"xraypanel/internal/node"
	"xraypanel/internal/store"
)

func pause(ctx context.Context, d time.Duration) bool {
	t := time.NewTimer(d)
	defer t.Stop()
	select {
	case <-ctx.Done():
		return false
	case <-t.C:
		return true
	}
}

func Run(ctx context.Context, db *store.Store, traffic *Traffic) {
	for ctx.Err() == nil {
		job, target, users, err := db.Claim()
		if err != nil {
			if !errors.Is(err, sql.ErrNoRows) {
				log.Printf("领取节点任务失败: %v", err)
			}
			if !pause(ctx, 2*time.Second) {
				return
			}
			continue
		}
		var release func()
		if job.Kind == "provision" || job.Kind == "sync" || job.Kind == "retire" {
			release = traffic.acquire(ctx, job.NodeID, true)
			if release == nil {
				return
			}
			collectAppliedTraffic(ctx, db, job.NodeID)
		}
		task, cancel := context.WithTimeout(ctx, 12*time.Minute)
		switch job.Kind {
		case "check":
			err = node.Check(task, target)
		case "retire":
			err = node.Retire(task, target)
		case "provision", "sync":
			target, err = node.Apply(task, target, users, job.Kind == "provision")
		default:
			err = fmt.Errorf("未知任务类型 %q", job.Kind)
		}
		cancel()
		for {
			e := db.Finish(job, target, err)
			if e == nil {
				if err == nil && (job.Kind == "sync" || job.Kind == "provision") {
					collectAppliedTraffic(ctx, db, job.NodeID)
				}
				break
			}
			if errors.Is(e, store.ErrConflict) || errors.Is(e, sql.ErrNoRows) {
				break // A newer operation already owns this result.
			}
			log.Printf("写入任务 %d 的结果失败: %v", job.ID, e)
			if !pause(ctx, time.Second) {
				break
			}
		}
		if release != nil {
			release()
		}
	}
}
