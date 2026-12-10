package store

import (
	"database/sql"
	"errors"
	"fmt"
	"time"
)

const jobCols = "id,node_id,revision,kind,status,attempts,last_error"

func scanJob(row scanner) (Job, error) {
	var j Job
	err := row.Scan(&j.ID, &j.NodeID, &j.Revision, &j.Kind, &j.Status, &j.Attempts, &j.LastError)
	return j, err
}

func (s *Store) Jobs() ([]Job, error) {
	rows, err := s.db.Query("SELECT " + jobCols + " FROM go_jobs ORDER BY id DESC LIMIT 200")
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	var jobs []Job
	for rows.Next() {
		j, err := scanJob(rows)
		if err != nil {
			return nil, err
		}
		jobs = append(jobs, j)
	}
	return jobs, rows.Err()
}

// Each revision has one target. New work replaces unclaimed retries; an in-flight
// job keeps its own snapshot and the worker serializes all jobs for that node.
func queue(tx *sql.Tx, id int64, kind string) error {
	if _, err := tx.Exec("UPDATE go_jobs SET status='superseded' WHERE node_id=? AND status='queued' AND kind<>'check'", id); err != nil {
		return err
	}
	if err := affected(tx.Exec("UPDATE go_nodes SET desired_version=desired_version+1,mode=?,status='pending',last_error='' WHERE id=?", kind, id)); err != nil {
		return err
	}
	_, err := tx.Exec("INSERT INTO go_jobs(node_id,revision,kind,status) SELECT id,desired_version,mode,'queued' FROM go_nodes WHERE id=?", id)
	return err
}

func syncAccounts(tx *sql.Tx) error {
	rows, err := tx.Query("SELECT id,mode FROM go_nodes WHERE target<>'' AND mode<>'retire'")
	if err != nil {
		return err
	}
	type target struct {
		id   int64
		mode string
	}
	var targets []target
	for rows.Next() {
		var t target
		if err = rows.Scan(&t.id, &t.mode); err != nil {
			rows.Close()
			return err
		}
		targets = append(targets, t)
	}
	err = rows.Err()
	rows.Close()
	if err != nil {
		return err
	}
	for _, t := range targets {
		if err = queue(tx, t.id, t.mode); err != nil {
			return err
		}
	}
	return nil
}

func (s *Store) Enqueue(id int64, kind string) error {
	switch kind {
	case "check", "retire", "provision", "sync":
	default:
		return fmt.Errorf("%w：未知任务类型", ErrInvalid)
	}
	return s.transaction(func(tx *sql.Tx) error {
		var draft, target, mode, status string
		var rev int64
		if err := tx.QueryRow("SELECT draft,target,mode,desired_version,status FROM go_nodes WHERE id=?", id).Scan(&draft, &target, &mode, &rev, &status); err != nil {
			return err
		}
		if status == "duplicate" {
			return fmt.Errorf("%w：修正迁移时重复的 SSH 目标后再执行任务", ErrConflict)
		}
		if kind == "check" {
			_, err := tx.Exec("INSERT INTO go_jobs(node_id,revision,kind,status) SELECT ?,?,'check','queued' WHERE NOT EXISTS(SELECT 1 FROM go_jobs WHERE node_id=? AND kind='check' AND status IN ('queued','running'))", id, rev, id)
			return err
		}
		if (kind == "sync" || kind == "retire") && target == "" {
			return fmt.Errorf("%w：节点尚未部署", ErrConflict)
		}
		if kind == "sync" && mode == "provision" {
			kind = "provision"
		}
		if _, err := tx.Exec("UPDATE go_nodes SET target=? WHERE id=?", draft, id); err != nil {
			return err
		}
		return queue(tx, id, kind)
	})
}

func (s *Store) Claim() (Job, Node, []User, error) {
	var j Job
	var n Node
	var users []User
	err := s.transaction(func(tx *sql.Tx) error {
		var err error
		j, err = scanJob(tx.QueryRow("SELECT "+jobCols+" FROM go_jobs j WHERE status='queued' AND next_attempt<=? AND NOT EXISTS(SELECT 1 FROM go_jobs r WHERE r.node_id=j.node_id AND r.status='running') ORDER BY id LIMIT 1", time.Now().Unix()))
		if err != nil {
			return err
		}
		var enc string
		err = tx.QueryRow("SELECT CASE WHEN ?='check' THEN draft ELSE target END FROM go_nodes WHERE id=?", j.Kind, j.NodeID).Scan(&enc)
		if err != nil {
			return err
		}
		n, err = s.unpack(enc)
		if err != nil {
			return err
		}
		n.ID = j.NodeID
		n.DesiredVersion = j.Revision
		if j.Kind == "sync" || j.Kind == "provision" {
			users, err = s.readUsers(tx, "WHERE enabled=1")
			if err != nil {
				return err
			}
			j.members = users
		}
		j.Attempts++
		j.Status = "running"
		return affected(tx.Exec("UPDATE go_jobs SET attempts=?,status='running' WHERE id=? AND status='queued'", j.Attempts, j.ID))
	})
	return j, n, users, err
}

func updateKeys(draft *Node, applied Node) {
	if draft.PrivateKey == "" {
		draft.PrivateKey = applied.PrivateKey
		draft.PublicKey = applied.PublicKey
		draft.ShortID = applied.ShortID
	}
	if draft.TLSCertMode == applied.TLSCertMode && draft.TLSCertPEM == applied.TLSCertPEM && draft.TLSCertPath == applied.TLSCertPath {
		draft.CertPin = applied.CertPin
	}
}

func (s *Store) Finish(j Job, n Node, runErr error) error {
	return s.transaction(func(tx *sql.Tx) error {
		var encDraft, encTarget string
		var desired int64
		const runningJob = `SELECT n.draft, n.target, n.desired_version
			FROM go_nodes n JOIN go_jobs j ON j.node_id = n.id
			WHERE j.status = 'running' AND j.id = ? AND n.id = ?
			  AND j.revision = ? AND j.kind = ? AND j.attempts = ?`
		row := tx.QueryRow(runningJob, j.ID, j.NodeID, j.Revision, j.Kind, j.Attempts)
		err := row.Scan(&encDraft, &encTarget, &desired)
		if errors.Is(err, sql.ErrNoRows) {
			return fmt.Errorf("%w：任务已过期", ErrConflict)
		}
		if err != nil {
			return err
		}
		if runErr != nil {
			msg := runErr.Error()
			status := "queued"
			delay := int64(5) << min(j.Attempts-1, 6)
			if j.Kind == "check" {
				status = "failed"
			} else if desired != j.Revision {
				status = "superseded"
			} else {
				if _, err = tx.Exec("UPDATE go_nodes SET status='error',last_error=? WHERE id=?", msg, j.NodeID); err != nil {
					return err
				}
			}
			_, err = tx.Exec("UPDATE go_jobs SET status=?,last_error=?,next_attempt=? WHERE id=?", status, msg, time.Now().Unix()+delay, j.ID)
			return err
		}
		if _, err = tx.Exec("UPDATE go_jobs SET status='done',last_error='' WHERE id=?", j.ID); err != nil {
			return err
		}
		if j.Kind == "check" {
			return nil
		}
		if _, err = tx.Exec("DELETE FROM go_members WHERE node_id=?", j.NodeID); err != nil {
			return err
		}
		if j.Kind == "retire" {
			if desired == j.Revision {
				_, err = tx.Exec("UPDATE go_nodes SET applied='',target='',applied_version=0,status='retired',mode='',last_error='' WHERE id=?", j.NodeID)
			} else {
				_, err = tx.Exec("UPDATE go_nodes SET applied='',applied_version=0 WHERE id=?", j.NodeID)
			}
			return err
		}
		// Record exactly what the worker sent, including the accounts at claim time.
		for _, u := range j.members {
			if _, err = tx.Exec("INSERT INTO go_members(node_id,user_id,credential) SELECT ?,id,? FROM users WHERE id=?", j.NodeID, credential(u), u.ID); err != nil {
				return err
			}
			// Keep the UUID actually deployed even if this account rotates while the job runs.
			if n.TrafficVersion >= 1 {
				_, err = tx.Exec("INSERT INTO go_traffic_members(node_id,user_id,identity) SELECT node_id,user_id,? FROM go_members WHERE node_id=? AND user_id=?", digest(u.UUID), j.NodeID, u.ID)
				if err != nil {
					return err
				}
			}
		}
		n.ID = j.NodeID
		applied, err := s.pack(n)
		if err != nil {
			return err
		}
		draft, err := s.unpack(encDraft)
		if err != nil {
			return err
		}
		updateKeys(&draft, n)
		encDraft, err = s.pack(draft)
		if err != nil {
			return err
		}
		if desired == j.Revision {
			_, err = tx.Exec("UPDATE go_nodes SET applied=?,target=?,draft=?,applied_version=?,mode='sync',status='ready',last_error='' WHERE id=?", applied, applied, encDraft, j.Revision, j.NodeID)
		} else {
			t, err := s.unpack(encTarget)
			if err != nil {
				return err
			}
			updateKeys(&t, n)
			encTarget, err = s.pack(t)
			if err != nil {
				return err
			}
			_, err = tx.Exec("UPDATE go_nodes SET applied=?,target=?,draft=?,applied_version=? WHERE id=?", applied, encTarget, encDraft, j.Revision, j.NodeID)
			return err
		}
		return err
	})
}
