package store

import (
	"database/sql"
	"errors"
	"os"
	"path/filepath"
	"testing"

	"golang.org/x/crypto/bcrypt"
)

func checkErr(t *testing.T, err error) {
	t.Helper()
	if err != nil {
		t.Fatal(err)
	}
}

func TestSnapshotsAndRevocation(t *testing.T) {
	dir := t.TempDir()
	s, err := Open(dir)
	checkErr(t, err)
	defer func() { s.Close() }()
	id, err := s.SaveNode(Node{Name: "原节点", Host: "host", Enabled: true})
	checkErr(t, err)
	uid, err := s.SaveUser(User{Name: "A", Enabled: true})
	checkErr(t, err)
	users, err := s.Users()
	checkErr(t, err)
	a := users[0]
	checkErr(t, s.Enqueue(id, "provision"))
	job, n, list, err := s.Claim()
	checkErr(t, err)
	if len(list) != 1 || list[0].ID != uid {
		t.Fatal("provision did not capture user A")
	}
	_, err = s.SaveUser(User{Name: "B", Enabled: true})
	checkErr(t, err)
	if _, _, _, err = s.Claim(); !errors.Is(err, sql.ErrNoRows) {
		t.Fatal("concurrent job on same node", err)
	}
	checkErr(t, s.Finish(job, n, nil))
	users, err = s.Users()
	checkErr(t, err)
	b := users[1]
	sub := func(tok string) []Node { t.Helper(); _, ns, e := s.Subscription(tok); checkErr(t, e); return ns }
	if len(sub(a.Token)) != 1 || len(sub(b.Token)) != 0 {
		t.Fatal("published unapplied account")
	}
	n, err = s.Node(id)
	checkErr(t, err)
	n.Name = "仅草稿"
	_, err = s.SaveNode(n)
	checkErr(t, err)
	job, n, list, err = s.Claim()
	checkErr(t, err)
	if n.Name != "原节点" || len(list) != 2 {
		t.Fatal("account sync used draft")
	}
	checkErr(t, s.Finish(job, n, nil))
	if ns := sub(b.Token); len(ns) != 1 || ns[0].Name != "原节点" {
		t.Fatal("wrong published snapshot")
	}
	checkErr(t, s.RotateCredentials(uid))
	if len(sub(a.Token)) != 0 {
		t.Fatal("rotated credentials published before apply")
	}
	job, n, list, err = s.Claim()
	checkErr(t, err)
	checkErr(t, s.Finish(job, n, errors.New("暂时离线")))
	n, err = s.Node(id)
	checkErr(t, err)
	if n.Status != "error" {
		t.Fatal(n.Status)
	}
	checkErr(t, s.DeleteUser(uid))
	if _, _, err = s.Subscription(a.Token); !errors.Is(err, sql.ErrNoRows) {
		t.Fatal("deleted token accepted")
	}
	job, n, list, err = s.Claim()
	checkErr(t, err)
	if len(list) != 1 || list[0].ID != b.ID {
		t.Fatal("deleted user included in pending retry")
	}
	checkErr(t, s.Close())
	s, err = Open(dir)
	checkErr(t, err)
	job, n, _, err = s.Claim()
	checkErr(t, err)
	if job.Attempts != 2 {
		t.Fatal("interrupted job not retried")
	}
	checkErr(t, s.Finish(job, n, nil))
	if err = s.DeleteNode(id); !errors.Is(err, ErrConflict) {
		t.Fatal("deleted deployed node")
	}
	n, err = s.Node(id)
	checkErr(t, err)
	n.Host = "changed"
	if _, err = s.SaveNode(n); !errors.Is(err, ErrConflict) {
		t.Fatal("moved deployed node")
	}
	checkErr(t, s.Enqueue(id, "retire"))
	job, n, _, err = s.Claim()
	checkErr(t, err)
	checkErr(t, s.Finish(job, n, nil))
	if len(sub(b.Token)) != 0 {
		t.Fatal("retired node published")
	}
	checkErr(t, s.DeleteNode(id))
}

func TestUniqueSSHIdentity(t *testing.T) {
	s, err := Open(t.TempDir())
	checkErr(t, err)
	defer s.Close()
	n := Node{Host: "EXAMPLE.test.", SSHPort: 22, SSHFingerprint: "SHA256:one"}
	id, err := s.SaveNode(n)
	checkErr(t, err)
	for _, duplicate := range []Node{{Host: "example.test", SSHPort: 22}, {Host: "host-alias", SSHPort: 2222, SSHFingerprint: n.SSHFingerprint}} {
		if _, err = s.SaveNode(duplicate); !errors.Is(err, ErrConflict) {
			t.Fatal("duplicate target accepted", err)
		}
	}
	n.ID = id
	n.Host = "example.test"
	_, err = s.SaveNode(n)
	checkErr(t, err)
	checkErr(t, s.DeleteNode(id))
	n.ID = 0
	_, err = s.SaveNode(n)
	checkErr(t, err)
}

func TestSetUserEnabledPreservesAccountAndQueuesOnlyChanges(t *testing.T) {
	s, err := Open(t.TempDir())
	checkErr(t, err)
	defer s.Close()
	id, err := s.SaveUser(User{Name: "Alice", Remark: "original", Enabled: true})
	checkErr(t, err)
	before, err := s.User(id)
	checkErr(t, err)
	nodeID, err := s.SaveNode(Node{Name: "node", Host: "node", Enabled: true})
	checkErr(t, err)
	checkErr(t, s.Enqueue(nodeID, "provision"))

	for i, step := range []struct {
		enabled bool
		jobs    int
	}{{false, 2}, {false, 2}, {true, 3}} {
		checkErr(t, s.SetUserEnabled(id, step.enabled))
		jobs, err := s.Jobs()
		checkErr(t, err)
		if len(jobs) != step.jobs {
			t.Fatalf("step %d: got %d jobs, want %d", i, len(jobs), step.jobs)
		}
		user, err := s.User(id)
		checkErr(t, err)
		if user.Enabled != step.enabled || user.Name != before.Name || user.Remark != before.Remark ||
			user.UUID != before.UUID || user.Token != before.Token || user.HYPassword != before.HYPassword {
			t.Fatalf("step %d: unexpected change to account", i)
		}
	}
}

func TestHiddenNodeStillReceivesRevocations(t *testing.T) {
	s, err := Open(t.TempDir())
	checkErr(t, err)
	defer s.Close()
	id, err := s.SaveNode(Node{Host: "node", Name: "node", Enabled: true})
	checkErr(t, err)
	uid, err := s.SaveUser(User{Name: "A", Enabled: true})
	checkErr(t, err)
	user, err := s.User(uid)
	checkErr(t, err)
	checkErr(t, s.Enqueue(id, "provision"))
	j, n, _, err := s.Claim()
	checkErr(t, err)
	n.PrivateKey = "generated-private"
	n.PublicKey = "public"
	n.ShortID = "short"
	checkErr(t, s.Finish(j, n, nil))
	n, err = s.Node(id)
	checkErr(t, err)
	if n.PrivateKey != "generated-private" {
		t.Fatal("generated keys lost")
	}
	n.Enabled = false
	_, err = s.SaveNode(n)
	checkErr(t, err)
	_, published, err := s.Subscription(user.Token)
	checkErr(t, err)
	if len(published) != 0 {
		t.Fatal("hidden node still published")
	}
	user.Enabled = false
	_, err = s.SaveUser(user)
	checkErr(t, err)
	j, n, users, err := s.Claim()
	checkErr(t, err)
	if j.Kind != "sync" || len(users) != 0 {
		t.Fatal("revocation not sent to hidden node")
	}
	checkErr(t, s.Finish(j, n, nil))
}

func TestLegacyImportAndSession(t *testing.T) {
	dir := t.TempDir()
	path := filepath.Join(dir, "panel.db")
	db, err := sql.Open("sqlite", path)
	checkErr(t, err)
	_, err = db.Exec(`CREATE TABLE nodes(id INTEGER PRIMARY KEY,name TEXT,host TEXT,ssh_secret_enc TEXT,status TEXT);
	CREATE TABLE users(id INTEGER PRIMARY KEY,name TEXT,uuid TEXT,remark TEXT,enabled INTEGER,created_at TEXT);
	CREATE TABLE admin(id INTEGER PRIMARY KEY,username TEXT,password_hash TEXT);
	INSERT INTO nodes VALUES(9,'legacy','host','gAAAAABrGg3Tg9I31VVI8LF3QKAHJKCe5j_vPnetgrcQ6qKZt1GyAX2H2VAVdSpO1D3M4BmLW17aUzdMimauZ86UMd4YdIi8cA==','ready');
	INSERT INTO users VALUES(4,'existing','legacy-uuid','note',1,'2025');`)
	checkErr(t, err)
	hash, err := bcrypt.GenerateFromPassword([]byte("legacy-password"), bcrypt.MinCost)
	checkErr(t, err)
	_, err = db.Exec("INSERT INTO admin VALUES(1,'admin',?)", string(hash))
	checkErr(t, err)
	checkErr(t, db.Close())
	if s, err := Open(dir); err == nil {
		s.Close()
		t.Fatal("missing legacy key accepted")
	}
	if _, err = os.Stat(filepath.Join(dir, "secret.key")); !errors.Is(err, os.ErrNotExist) {
		t.Fatal("missing key was replaced")
	}
	checkErr(t, os.WriteFile(filepath.Join(dir, "secret.key"), []byte("MDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDA="), 0600))
	s, err := Open(dir)
	checkErr(t, err)
	defer s.Close()
	if s2, err := Open(dir); err == nil {
		s2.Close()
		t.Fatal("second writer allowed")
	}
	n, err := s.Node(9)
	checkErr(t, err)
	if n.SSHSecret != "test-ssh-secret" || n.Status != "migration" {
		t.Fatal("legacy node not imported")
	}
	if err = s.DeleteNode(9); !errors.Is(err, ErrConflict) {
		t.Fatal("deletion permitted before retirement")
	}
	if !s.Authenticate("admin", "legacy-password") {
		t.Fatal("legacy bcrypt did not authenticate")
	}
	token, err := s.NewSession("admin")
	checkErr(t, err)
	if user, err := s.Session(token); err != nil || user != "admin" {
		t.Fatal(user, err)
	}
	checkErr(t, s.Logout(token))
	if _, err = s.Session(token); !errors.Is(err, sql.ErrNoRows) {
		t.Fatal("session not revoked")
	}
	users, err := s.Users()
	checkErr(t, err)
	u := users[0]
	if u.ID != 4 || u.UUID != "legacy-uuid" || u.Token == "" || u.HYPassword == "" {
		t.Fatal("legacy account credentials missing")
	}
	checkErr(t, s.RotateToken(u.ID))
	if _, _, err = s.Subscription(u.Token); !errors.Is(err, sql.ErrNoRows) {
		t.Fatal("old subscription token accepted")
	}
}
