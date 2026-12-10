export const protocols = [
  { id: 'vless_reality', name: 'VLESS · Reality', field: 'public_port', port: 443, transport: 'TCP' },
  {
    id: 'trojan_reality',
    name: 'Trojan · Reality',
    field: 'port_trojan_reality',
    port: 8443,
    transport: 'TCP',
  },
  {
    id: 'trojan_tls',
    name: 'Trojan · TLS',
    field: 'port_trojan_tls',
    port: 9443,
    transport: 'TCP',
    cert: true,
  },
  { id: 'hysteria2', name: 'Hysteria2', field: 'port_hysteria2', port: 5678, transport: 'UDP', cert: true },
  {
    id: 'vless_ws_tls',
    name: 'VLESS · WebSocket',
    field: 'port_vless_ws_tls',
    port: 2083,
    transport: 'TCP',
    cert: true,
  },
  {
    id: 'vless_grpc_tls',
    name: 'VLESS · gRPC',
    field: 'port_vless_grpc_tls',
    port: 2053,
    transport: 'TCP',
    cert: true,
  },
]

export function protocolName(id) {
  return protocols.find((item) => item.id === id)?.name || id
}

export const jobNames = { provision: '部署节点', sync: '同步配置', check: '检测节点', retire: '退役节点' }
const states = {
  new: ['待部署', 'muted'],
  pending: ['待处理', 'amber'],
  queued: ['排队中', 'amber'],
  running: ['执行中', 'blue'],
  provisioning: ['部署中', 'blue'],
  ready: ['就绪', 'green'],
  success: ['已完成', 'green'],
  succeeded: ['已完成', 'green'],
  done: ['已完成', 'green'],
  failed: ['失败', 'red'],
  error: ['异常', 'red'],
  offline: ['离线', 'red'],
  retired: ['已退役', 'muted'],
  disabled: ['已停用', 'muted'],
  cancelled: ['已取消', 'muted'],
  retry: ['待重试', 'amber'],
  retrying: ['重试中', 'amber'],
  superseded: ['由新任务替代', 'muted'],
  migration: ['待迁移确认', 'amber'],
  duplicate: ['地址重复', 'red'],
}
export function stateInfo(key) {
  return states[key] || [key || '未知', 'muted']
}

export function newNode(source) {
  const fields = {
    name: '',
    host: '',
    ssh_port: 22,
    ssh_user: 'root',
    ssh_fingerprint: '',
    auth_type: 'key',
    ssh_secret: '',
    enabled: true,
    protocols: ['vless_reality'],
    sni: 'www.microsoft.com',
    dest: 'www.microsoft.com:443',
    ws_path: '/ws',
    grpc_service_name: 'grpc',
    tls_domain: '',
    tls_cert_mode: 'path',
    tls_cert_path: '/usr/local/etc/xray/cert.pem',
    tls_key_path: '/usr/local/etc/xray/key.pem',
    tls_cert_pem: '',
    tls_key_pem: '',
  }
  for (const p of protocols) fields[p.field] = p.port
  if (source) {
    for (const key of Object.keys(fields)) {
      if (source[key] != null && !['ssh_secret', 'tls_cert_pem', 'tls_key_pem'].includes(key))
        fields[key] = source[key]
    }
    fields.protocols = [...(source.protocols || [])]
  }
  return fields
}
