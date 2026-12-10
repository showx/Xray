package store

import (
	"database/sql"
	"errors"
	"testing"
	"time"

	"xraypanel/internal/domain"
)

func finishTrafficJob(t *testing.T, s *Store) Node {
	t.Helper()
	j, n, _, err := s.Claim()
	checkErr(t, err)
	n.TrafficVersion = 1
	checkErr(t, s.Finish(j, n, nil))
	return n
}

func TestTrafficSnapshots(t *testing.T) {
	dir := t.TempDir()
	s, err := Open(dir)
	checkErr(t, err)
	defer func() { s.Close() }()
	uid, err := s.SaveUser(User{Name: "active", Enabled: true})
	checkErr(t, err)
	_, err = s.SaveUser(User{Name: "idle", Enabled: true})
	checkErr(t, err)
	_, err = s.SaveUser(User{Name: "unused"})
	checkErr(t, err)
	u, err := s.User(uid)
	checkErr(t, err)
	if u.Traffic != nil {
		t.Fatal("unmeasured user has a reading")
	}
	var nodes []Node
	for _, host := range []string{"one", "two"} {
		id, err := s.SaveNode(Node{Host: host, Enabled: true})
		checkErr(t, err)
		if _, err = s.TrafficNode(id); !errors.Is(err, sql.ErrNoRows) {
			t.Fatal("draft eligible for traffic collection", err)
		}
		checkErr(t, s.Enqueue(id, "provision"))
		finishTrafficJob(t, s)
		n, err := s.TrafficNode(id)
		checkErr(t, err)
		nodes = append(nodes, n)
	}
	eligible, err := s.TrafficNodes()
	checkErr(t, err)
	if len(eligible) != len(nodes) {
		t.Fatal("missing eligible nodes")
	}
	record := func(n Node, sec int64, core, epoch string, up, down int64) {
		t.Helper()
		checkErr(t, s.RecordTraffic(n.ID, n.AppliedVersion, time.Unix(sec, 0), domain.TrafficSnapshot{
			Core: core, Epoch: epoch, Counters: map[string]domain.TrafficCounter{u.UUID: {UploadBytes: up, DownloadBytes: down}},
		}))
	}
	record(nodes[0], 10, "xray", "epoch1", 100, 20)
	record(nodes[0], 11, "xray", "epoch1", 110, 30)
	checkErr(t, s.Close())
	s, err = Open(dir)
	checkErr(t, err)
	record(nodes[0], 11, "xray", "epoch1", 110, 30)
	record(nodes[0], 12, "xray", "epoch1", 110, 30)
	record(nodes[0], 13, "xray", "epoch2", 400, 40) // New process can surpass the old high-water mark before a poll.
	record(nodes[0], 12, "xray", "epoch1", 120, 35) // Late old-epoch response.
	record(nodes[0], 14, "xray", "epoch2", 3, 50)   // An individual counter was cleared.
	record(nodes[0], 14, "hysteria2", "epoch1", 8, 5)
	record(nodes[1], 15, "xray", "epoch1", 7, 2)
	expected := domain.UserTraffic{TrafficCounter: domain.TrafficCounter{UploadBytes: 528, DownloadBytes: 87}, SampledAt: 15}
	users, err := s.Users()
	checkErr(t, err)
	if users[0].Traffic == nil || *users[0].Traffic != expected {
		t.Fatalf("wrong lifetime total: %+v", users[0].Traffic)
	}
	if users[1].Traffic == nil || *users[1].Traffic != (domain.UserTraffic{SampledAt: 15}) || users[2].Traffic != nil {
		t.Fatal("idle deployed user and unused user were not distinguished")
	}
	checkErr(t, s.Enqueue(nodes[0].ID, "retire"))
	finishTrafficJob(t, s)
	checkErr(t, s.DeleteNode(nodes[0].ID))
	u, err = s.User(uid)
	checkErr(t, err)
	if *u.Traffic != expected {
		t.Fatal("node deletion removed accumulated traffic")
	}
}

func TestTrafficUsesAppliedAccountIdentities(t *testing.T) {
	s, err := Open(t.TempDir())
	checkErr(t, err)
	defer s.Close()
	id, err := s.SaveNode(Node{Host: "h", Enabled: true})
	checkErr(t, err)
	uid, err := s.SaveUser(User{Name: "a", Enabled: true})
	checkErr(t, err)
	checkErr(t, s.Enqueue(id, "provision"))
	finishTrafficJob(t, s)
	n, err := s.TrafficNode(id)
	checkErr(t, err)
	old, err := s.User(uid)
	checkErr(t, err)
	checkErr(t, s.RotateCredentials(uid))
	u, err := s.User(uid)
	checkErr(t, err)
	sample := domain.TrafficSnapshot{Core: "xray", Epoch: "1", Counters: map[string]domain.TrafficCounter{
		old.UUID: {UploadBytes: 8}, u.UUID: {UploadBytes: 10},
	}}
	checkErr(t, s.RecordTraffic(id, n.AppliedVersion, time.Unix(2, 0), sample))
	u, err = s.User(uid)
	checkErr(t, err)
	if u.Traffic.UploadBytes != 8 {
		t.Fatal("rotated credentials took effect in accounting before deployment")
	}
	finishTrafficJob(t, s)
	if err := s.RecordTraffic(id, n.AppliedVersion, time.Unix(3, 0), sample); !errors.Is(err, ErrConflict) {
		t.Fatal("obsolete deployment snapshot was accepted", err)
	}
	n, err = s.TrafficNode(id)
	checkErr(t, err)
	checkErr(t, s.RecordTraffic(id, n.AppliedVersion, time.Unix(4, 0), sample))
	u, err = s.User(uid)
	checkErr(t, err)
	if u.Traffic.UploadBytes != 18 {
		t.Fatal("rotation lost or double-counted usage", u.Traffic)
	}
	checkErr(t, s.DeleteUser(uid))
	newID, err := s.SaveUser(User{Name: "b", UUID: old.UUID, Enabled: true})
	checkErr(t, err)
	checkErr(t, s.RecordTraffic(id, n.AppliedVersion, time.Unix(5, 0), sample))
	newUser, err := s.User(newID)
	checkErr(t, err)
	if newUser.Traffic != nil {
		t.Fatal("new account inherited traffic from a deleted account")
	}
}
