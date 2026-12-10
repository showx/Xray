package domain

type Node struct {
	ID                int64    `json:"id,omitempty"`
	DesiredVersion    int64    `json:"desired_version"`
	AppliedVersion    int64    `json:"applied_version"`
	TrafficVersion    int      `json:"traffic_version,omitempty"`
	Name              string   `json:"name,omitempty"`
	Host              string   `json:"host,omitempty"`
	SSHUser           string   `json:"ssh_user,omitempty"`
	AuthType          string   `json:"auth_type,omitempty"`
	SSHSecret         string   `json:"ssh_secret,omitempty"`
	SSHFingerprint    string   `json:"ssh_fingerprint,omitempty"`
	SNI               string   `json:"sni,omitempty"`
	Dest              string   `json:"dest,omitempty"`
	PrivateKey        string   `json:"private_key,omitempty"`
	PublicKey         string   `json:"public_key,omitempty"`
	ShortID           string   `json:"short_id,omitempty"`
	TLSDomain         string   `json:"tls_domain,omitempty"`
	TLSCertMode       string   `json:"tls_cert_mode,omitempty"`
	TLSCertPEM        string   `json:"tls_cert_pem,omitempty"`
	TLSKeyPEM         string   `json:"tls_key_pem,omitempty"`
	TLSCertPath       string   `json:"tls_cert_path,omitempty"`
	TLSKeyPath        string   `json:"tls_key_path,omitempty"`
	WSPath            string   `json:"ws_path,omitempty"`
	GRPCServiceName   string   `json:"grpc_service_name,omitempty"`
	CertPin           string   `json:"cert_pin,omitempty"`
	Status            string   `json:"status,omitempty"`
	LastError         string   `json:"last_error,omitempty"`
	SSHPort           int      `json:"ssh_port,omitempty"`
	PublicPort        int      `json:"public_port,omitempty"`
	PortTrojanReality int      `json:"port_trojan_reality,omitempty"`
	PortTrojanTLS     int      `json:"port_trojan_tls,omitempty"`
	PortHysteria2     int      `json:"port_hysteria2,omitempty"`
	PortVLESSWSTLS    int      `json:"port_vless_ws_tls,omitempty"`
	PortVLESSGRPCTLS  int      `json:"port_vless_grpc_tls,omitempty"`
	Protocols         []string `json:"protocols,omitempty"`
	Enabled           bool     `json:"enabled"`
}

type User struct {
	ID         int64        `json:"id,omitempty"`
	Name       string       `json:"name,omitempty"`
	UUID       string       `json:"uuid,omitempty"`
	Remark     string       `json:"remark,omitempty"`
	Token      string       `json:"token,omitempty"`
	HYPassword string       `json:"hy_password,omitempty"`
	Enabled    bool         `json:"enabled"`
	Traffic    *UserTraffic `json:"traffic,omitempty"`
}

// TrafficCounter is measured from the client's point of view.
type TrafficCounter struct {
	UploadBytes   int64 `json:"upload_bytes"`
	DownloadBytes int64 `json:"download_bytes"`
}

type UserTraffic struct {
	TrafficCounter
	SampledAt int64 `json:"sampled_at"` // Unix seconds of the most recent successful observation.
}

// TrafficSnapshot is one complete, non-destructive reading of a single core.
// Epoch identifies its process instance, and counter keys are deployed user UUIDs.
type TrafficSnapshot struct {
	Core     string
	Epoch    string
	Counters map[string]TrafficCounter
}
