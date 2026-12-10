<script setup>
import { computed, ref, watch } from 'vue'
import { ArrowLeft, Save } from '@lucide/vue'
import { api } from '../api.js'
import { newNode, protocols } from '../catalog.js'
const props = defineProps({ node: Object })
const emit = defineEmits(['saved', 'unauthorized'])
const form = ref(newNode(props.node))
watch(() => form.value.auth_type, () => { form.value.ssh_secret = '' })
const busy = ref(false),
  error = ref('')
const selected = computed(() => protocols.filter((p) => form.value.protocols.includes(p.id)))
const needReality = computed(() => selected.value.some((p) => p.id.endsWith('_reality')))
const needCert = computed(() => selected.value.some((p) => p.cert))
const back = computed(() => (props.node ? '#/nodes/' + props.node.id : '#/nodes'))
async function save() {
  busy.value = true
  error.value = ''
  try {
    if (!selected.value.length) throw new Error('请至少选择一种协议。')
    const ports = selected.value.map((p) => p.transport + '/' + form.value[p.field])
    if (new Set(ports).size !== ports.length) throw new Error('同一传输层的监听端口不能重复。')
    const saved = await api(
      '/nodes' + (props.node ? '/' + props.node.id : ''),
      props.node ? 'PUT' : 'POST',
      form.value,
    )
    emit('saved', saved?.id || props.node?.id)
  } catch (e) {
    if (e.status === 401) emit('unauthorized')
    error.value = e.message
  } finally {
    busy.value = false
  }
}
</script>
<template>
  <a class="back" :href="back"><ArrowLeft :size="16" />返回节点{{ node ? '详情' : '列表' }}</a>
  <div class="page-head">
    <h1>{{ node ? '编辑节点' : '添加节点' }}</h1>
  </div>
  <form @submit.prevent="save" class="editor stack">
    <section class="card">
      <div class="card-head"><h2>主机与 SSH</h2></div>
      <div class="form-grid">
        <label
          >节点名称<input v-model.trim="form.name" required maxlength="120" placeholder="例如：东京 01"
        /></label>
        <label
          >主机地址<input v-model.trim="form.host" required placeholder="IP 地址或域名" spellcheck="false"
        /></label>
        <label class="wide check"><input v-model="form.enabled" type="checkbox" />发布到账号订阅</label>
        <label>SSH 用户<input v-model.trim="form.ssh_user" required autocomplete="off" /></label>
        <label
          >SSH 端口<input v-model.number="form.ssh_port" type="number" min="1" max="65535" required
        /></label>
        <label class="wide"
          >SSH 主机指纹<input
            v-model.trim="form.ssh_fingerprint"
            required
            placeholder="SHA256:…"
            spellcheck="false"
          />
          <small>从 VPS 控制台或可信管理员处核对主机公钥的 SHA-256 指纹。</small></label
        >
        <label
          >SSH 验证方式<select v-model="form.auth_type">
            <option value="key">私钥</option>
            <option value="password">密码</option>
          </select></label
        >
        <label v-if="form.auth_type === 'password'"
          >SSH 密码<input
            v-model="form.ssh_secret"
            type="password"
            :required="!node || node.auth_type !== form.auth_type"
            :placeholder="node && node.auth_type === form.auth_type ? '留空沿用现有密码' : ''"
            autocomplete="new-password"
        /></label>
        <label v-else class="wide"
          >SSH 私钥<textarea
            v-model="form.ssh_secret"
            :required="!node || node.auth_type !== form.auth_type"
            rows="3"
            :placeholder="node && node.auth_type === form.auth_type ? '留空沿用现有私钥' : '粘贴完整私钥'"
            spellcheck="false"
            autocomplete="off"
          />
        </label>
      </div>
    </section>
    <section class="card">
      <div class="card-head">
        <h2>入站协议</h2>
        <span class="count">{{ selected.length }} 项已选</span>
      </div>
      <div class="proto-grid">
        <div
          v-for="p in protocols"
          :key="p.id"
          class="proto-card"
          :class="{ selected: form.protocols.includes(p.id) }"
        >
          <label class="check"
            ><input v-model="form.protocols" type="checkbox" :value="p.id" /><strong>{{
              p.name
            }}</strong></label
          >
          <label v-if="form.protocols.includes(p.id)" class="port"
            >{{ p.transport }} 端口<input
              v-model.number="form[p.field]"
              type="number"
              min="1"
              max="65535"
              required
          /></label>
        </div>
      </div>
      <div
        class="form-grid"
        v-if="
          needReality || form.protocols.includes('vless_ws_tls') || form.protocols.includes('vless_grpc_tls')
        "
      >
        <template v-if="needReality">
          <label>Reality SNI<input v-model.trim="form.sni" required spellcheck="false" /></label>
          <label
            >Reality 目标（主机:端口）<input v-model.trim="form.dest" required spellcheck="false"
          /></label>
        </template>
        <label v-if="form.protocols.includes('vless_ws_tls')"
          >WebSocket 路径<input v-model.trim="form.ws_path" required
        /></label>
        <label v-if="form.protocols.includes('vless_grpc_tls')"
          >gRPC 服务名<input v-model.trim="form.grpc_service_name" required
        /></label>
      </div>
    </section>
    <section class="card" v-if="needCert">
      <div class="card-head"><h2>TLS 证书</h2></div>
      <div class="form-grid">
        <label>TLS 域名<input v-model.trim="form.tls_domain" required placeholder="vpn.example.com" /></label>
        <label
          >证书来源<select v-model="form.tls_cert_mode">
            <option value="path">节点已有证书</option>
            <option value="paste">上传 PEM 内容</option>
          </select></label
        >
        <template v-if="form.tls_cert_mode === 'path'">
          <label>节点证书绝对路径<input v-model.trim="form.tls_cert_path" required pattern="/.*" /></label>
          <label>节点私钥绝对路径<input v-model.trim="form.tls_key_path" required pattern="/.*" /></label>
        </template>
        <template v-else>
          <label
            >证书 PEM<textarea
              v-model="form.tls_cert_pem"
              :required="!node || node.tls_cert_mode !== 'paste'"
              rows="4"
              :placeholder="node?.tls_cert_mode === 'paste' ? '留空沿用原证书' : ''"
              spellcheck="false"
            />
          </label>
          <label
            >私钥 PEM<textarea
              v-model="form.tls_key_pem"
              :required="!node || node.tls_cert_mode !== 'paste'"
              rows="4"
              :placeholder="node?.tls_cert_mode === 'paste' ? '留空沿用原私钥' : ''"
              spellcheck="false"
              autocomplete="off"
            />
          </label>
        </template>
        <p class="help wide">Hysteria2 和 TLS 入站均需配置与域名匹配、客户端信任的证书。</p>
      </div>
    </section>
    <p v-if="error" class="notice error" role="alert">{{ error }}</p>
    <div class="actions">
      <button class="primary" :disabled="busy">
        <Save :size="16" />{{ busy ? '正在保存…' : '保存节点' }}</button
      ><a :href="back" class="button">取消</a>
    </div>
  </form>
</template>
