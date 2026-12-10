// Package store owns the panel's local SQLite database and durable reconciliation queue.
package store

import (
	"database/sql"
	"errors"
	"fmt"
	"os"
	"path/filepath"

	_ "modernc.org/sqlite"
	"xraypanel/internal/domain"
)

type Node = domain.Node
type User = domain.User

type Store struct {
	db   *sql.DB
	lock *sql.DB
	key  []byte
}

type Job struct {
	ID        int64  `json:"id"`
	NodeID    int64  `json:"node_id"`
	Revision  int64  `json:"revision"`
	Kind      string `json:"kind"`
	Status    string `json:"status"`
	LastError string `json:"last_error,omitempty"`
	Attempts  int    `json:"attempts"`
	members   []User
}

const schema = `
CREATE TABLE IF NOT EXISTS admin (
    id INTEGER PRIMARY KEY CHECK(id = 1),
    username TEXT NOT NULL,
    password_hash TEXT NOT NULL
);
CREATE TABLE IF NOT EXISTS users (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    name TEXT NOT NULL,
    uuid TEXT NOT NULL UNIQUE,
    enabled INTEGER NOT NULL,
    remark TEXT NOT NULL,
    created_at TEXT NOT NULL
);
CREATE TABLE IF NOT EXISTS settings (
    key TEXT PRIMARY KEY,
    value TEXT NOT NULL
);
CREATE TABLE IF NOT EXISTS go_sessions (
    hash BLOB PRIMARY KEY,
    username TEXT NOT NULL,
    expires INTEGER NOT NULL
);
CREATE TABLE IF NOT EXISTS go_credentials (
    user_id INTEGER PRIMARY KEY REFERENCES users(id) ON DELETE CASCADE,
    lookup BLOB NOT NULL UNIQUE,
    token_enc TEXT NOT NULL,
    hy_enc TEXT NOT NULL
);
CREATE TABLE IF NOT EXISTS go_nodes (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    draft TEXT NOT NULL,
    target TEXT NOT NULL DEFAULT '',
    applied TEXT NOT NULL DEFAULT '',
    desired_version INTEGER NOT NULL DEFAULT 0,
    applied_version INTEGER NOT NULL DEFAULT 0,
    mode TEXT NOT NULL DEFAULT '',
    status TEXT NOT NULL DEFAULT 'new',
    last_error TEXT NOT NULL DEFAULT ''
);
CREATE TABLE IF NOT EXISTS go_targets (
    node_id INTEGER PRIMARY KEY REFERENCES go_nodes(id) ON DELETE CASCADE,
    endpoint TEXT NOT NULL UNIQUE,
    fingerprint TEXT UNIQUE
);
CREATE TABLE IF NOT EXISTS go_jobs (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    node_id INTEGER NOT NULL,
    revision INTEGER NOT NULL,
    kind TEXT NOT NULL,
    status TEXT NOT NULL,
    attempts INTEGER NOT NULL DEFAULT 0,
    next_attempt INTEGER NOT NULL DEFAULT 0,
    last_error TEXT NOT NULL DEFAULT ''
);
CREATE INDEX IF NOT EXISTS go_jobs_due ON go_jobs(status,next_attempt,id);
CREATE INDEX IF NOT EXISTS go_jobs_node ON go_jobs(node_id,status);
CREATE TABLE IF NOT EXISTS go_members (
    node_id INTEGER NOT NULL REFERENCES go_nodes(id) ON DELETE CASCADE,
    user_id INTEGER NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    credential BLOB NOT NULL,
    PRIMARY KEY(node_id, user_id)
);
CREATE TABLE IF NOT EXISTS go_traffic_members (
    node_id INTEGER NOT NULL,
    user_id INTEGER NOT NULL,
    identity BLOB NOT NULL,
    PRIMARY KEY(node_id, user_id),
    FOREIGN KEY(node_id, user_id) REFERENCES go_members(node_id, user_id) ON DELETE CASCADE
);
CREATE TABLE IF NOT EXISTS go_traffic_samples (
    node_id INTEGER NOT NULL REFERENCES go_nodes(id) ON DELETE CASCADE,
    core TEXT NOT NULL,
    epoch TEXT NOT NULL,
    observed_ns INTEGER NOT NULL,
    PRIMARY KEY(node_id, core)
);
CREATE TABLE IF NOT EXISTS go_traffic_readings (
    node_id INTEGER NOT NULL,
    core TEXT NOT NULL,
    user_id INTEGER NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    identity BLOB NOT NULL,
    up INTEGER NOT NULL,
    down INTEGER NOT NULL,
    PRIMARY KEY(node_id, core, user_id),
    FOREIGN KEY(node_id, core) REFERENCES go_traffic_samples(node_id, core) ON DELETE CASCADE
);
CREATE TABLE IF NOT EXISTS go_user_traffic (
    user_id INTEGER PRIMARY KEY REFERENCES users(id) ON DELETE CASCADE,
    up INTEGER NOT NULL,
    down INTEGER NOT NULL,
    sampled_at INTEGER NOT NULL
);
`

func Open(dir string) (*Store, error) {
	if err := os.MkdirAll(dir, 0700); err != nil {
		return nil, err
	}
	if err := os.Chmod(dir, 0700); err != nil {
		return nil, err
	}
	lock, err := sql.Open("sqlite", filepath.Join(dir, "instance.lock"))
	if err != nil {
		return nil, err
	}
	lock.SetMaxOpenConns(1)
	// A separate SQLite file provides a process-lifetime OS lock, released even after a crash.
	if _, err = lock.Exec("BEGIN EXCLUSIVE"); err != nil {
		lock.Close()
		return nil, fmt.Errorf("面板数据目录已被使用: %w", err)
	}
	db, err := sql.Open("sqlite", filepath.Join(dir, "panel.db"))
	if err != nil {
		lock.Close()
		return nil, err
	}
	db.SetMaxOpenConns(1)
	s := &Store{db: db, lock: lock}
	if _, err = db.Exec("PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000"); err != nil {
		s.Close()
		return nil, err
	}
	err = s.transaction(func(tx *sql.Tx) error {
		if _, err := tx.Exec(schema); err != nil {
			return err
		}
		var marker string
		err := tx.QueryRow("SELECT value FROM settings WHERE key='go_key_check'").Scan(&marker)
		if err != nil && !errors.Is(err, sql.ErrNoRows) {
			return err
		}
		canCreateKey := marker == ""
		if canCreateKey {
			legacy, e := hasLegacyNodes(tx)
			if e != nil {
				return e
			}
			if legacy {
				var needsKey bool
				if e = tx.QueryRow("SELECT EXISTS(SELECT 1 FROM nodes WHERE ssh_secret_enc<>'')").Scan(&needsKey); e != nil {
					return e
				}
				canCreateKey = !needsKey
			}
		}
		s.key, err = loadKey(dir, canCreateKey)
		if err != nil {
			return err
		}
		if marker != "" {
			b, err := s.unseal(marker)
			if err != nil || string(b) != "xraypanel" {
				return errors.New("数据解密失败，请恢复配套的 secret.key")
			}
		} else {
			if err = s.migrate(tx); err != nil {
				return err
			}
			marker, err = s.seal([]byte("xraypanel"))
			if err != nil {
				return err
			}
			if _, err = tx.Exec("INSERT INTO settings(key,value) VALUES('go_key_check',?)", marker); err != nil {
				return err
			}
		}
		_, err = tx.Exec("UPDATE go_jobs SET status='superseded' WHERE status='running' AND kind<>'check' AND revision<>(SELECT desired_version FROM go_nodes WHERE id=node_id); UPDATE go_jobs SET status='queued',next_attempt=0 WHERE status='running'")
		return err
	})
	if err != nil {
		s.Close()
		return nil, err
	}
	return s, nil
}

func (s *Store) Close() error {
	return errors.Join(s.db.Close(), s.lock.Close())
}

func (s *Store) transaction(f func(*sql.Tx) error) error {
	tx, err := s.db.Begin()
	if err != nil {
		return err
	}
	defer tx.Rollback()
	if err = f(tx); err != nil {
		return err
	}
	return tx.Commit()
}

func (s *Store) Titles() (panel, subscription string, err error) {
	err = s.db.QueryRow(`SELECT
		COALESCE(NULLIF((SELECT value FROM settings WHERE key='panel_title'), ''), 'Xray 集群面板'),
		COALESCE(NULLIF((SELECT value FROM settings WHERE key='subscription_title'), ''), 'Xray 订阅')`).Scan(&panel, &subscription)
	return
}

func (s *Store) SetTitles(panel, subscription *string) error {
	return s.transaction(func(tx *sql.Tx) error {
		for key, value := range map[string]*string{"panel_title": panel, "subscription_title": subscription} {
			if value != nil {
				if _, err := tx.Exec("INSERT INTO settings(key,value) VALUES(?,?) ON CONFLICT(key) DO UPDATE SET value=excluded.value", key, *value); err != nil {
					return err
				}
			}
		}
		return nil
	})
}

func affected(r sql.Result, err error) error {
	if err != nil {
		return err
	}
	n, err := r.RowsAffected()
	if err == nil && n == 0 {
		return sql.ErrNoRows
	}
	return err
}
