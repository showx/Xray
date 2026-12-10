package node

import "testing"

func TestCoreTrafficCounters(t *testing.T) {
	const epoch = "ef68c0bcaccb4bcb99e9273270aa87d7"
	const id = "62332e39-3ff8-4653-907b-9c5c637fb312"
	for core, data := range map[string]string{
		"xray": `{"stat":[{"name":"user>>>` + id + `>>>traffic>>>uplink","value":"9007199254740993"},{"name":"user>>>` + id + `>>>traffic>>>downlink","value":34}]}`,
		hy:     `{"` + id + `":{"tx":9007199254740993,"rx":34},"_unissued":{"tx":0,"rx":0}}`,
	} {
		s, err := parseTraffic(core, []byte(epoch+"\n"+data))
		c := s.Counters[id]
		if err != nil || s.Core != core || s.Epoch != epoch || len(s.Counters) != 1 || c.UploadBytes != 9007199254740993 || c.DownloadBytes != 34 {
			t.Fatalf("invalid %s traffic or loss of precision: %v", core, err)
		}
		empty, err := parseTraffic(core, []byte(epoch+"\n{}"))
		if err != nil || len(empty.Counters) != 0 {
			t.Fatalf("%s idle sample: %v", core, err)
		}
	}
	for _, bad := range []string{"", epoch + "\nnull", epoch + "\n{", "unknown\n{}", epoch + "\n{\"" + id + "\":{\"tx\":-1,\"rx\":0}}"} {
		if _, err := parseTraffic(hy, []byte(bad)); err == nil {
			t.Fatal("accepted incomplete or corrupt sample")
		}
	}
}
