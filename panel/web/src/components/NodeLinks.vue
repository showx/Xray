<script setup>
import { computed, ref, watch } from 'vue'
import { Copy } from '@lucide/vue'
import { api } from '../api.js'
import { protocolName } from '../catalog.js'
import LinkQr from './LinkQr.vue'
const props = defineProps({ node: Object, users: Array })
const emit = defineEmits(['unauthorized'])
const selected = ref(''),
  links = ref(null),
  busy = ref(false),
  error = ref(''),
  copied = ref('')
let version = 0
const selectedUser = computed(() => props.users.find((u) => String(u.id) === selected.value && u.enabled))
watch(
  [
    () => props.node.id,
    () => props.node.applied_version,
    selected,
    () => selectedUser.value?.id,
    () => selectedUser.value?.uuid,
    () => selectedUser.value?.hy_password,
  ],
  () => {
    version++
    links.value = null
    busy.value = false
    copied.value = error.value = ''
  },
)
async function load() {
  const ticket = ++version
  busy.value = true
  error.value = ''
  links.value = null
  copied.value = ''
  try {
    const data = await api('/nodes/' + props.node.id + '/links?user_id=' + encodeURIComponent(selected.value))
    if (version === ticket) links.value = data || []
  } catch (e) {
    if (e.status === 401) emit('unauthorized')
    if (version === ticket) error.value = e.message
  } finally {
    if (version === ticket) busy.value = false
  }
}
async function copy(row, event) {
  const input = event.currentTarget.closest('.copy-field').querySelector('input')
  try {
    await navigator.clipboard.writeText(row.link)
    copied.value = row.protocol
  } catch {
    input.type = 'text'
    input.focus()
    input.select()
    copied.value = 'manual'
  }
}
</script>
<template>
  <section class="card">
    <div class="card-head"><h2>分享链接</h2></div>
    <div class="card-body stack">
      <div class="actions">
        <select v-model="selected" aria-label="选择分享账号">
          <option value="">选择启用的账号</option>
          <option v-for="u in users.filter((item) => item.enabled)" :key="u.id" :value="String(u.id)">
            {{ u.name }}
          </option>
        </select>
        <button @click="load" :disabled="!selectedUser || busy">{{ busy ? '正在获取…' : '获取链接' }}</button>
      </div>
      <p v-if="error" class="notice error" role="alert">{{ error }}</p>
      <p v-if="links?.length === 0" class="help">该账号在此节点尚无已发布的可用线路。</p>
      <div v-for="row in links" :key="row.protocol" class="link-field">
        <label :for="'share-' + row.protocol">{{ protocolName(row.protocol) }}</label>
        <div class="copy-field">
          <input
            :id="'share-' + row.protocol"
            readonly
            type="password"
            :value="row.link"
            @focus="$event.target.select()"
            autocomplete="off"
          />
          <button type="button" @click="copy(row, $event)">
            <Copy :size="15" />{{ copied === row.protocol ? '已复制' : '复制' }}
          </button>
          <LinkQr
            :value="selectedUser ? row.link : ''"
            :title="protocolName(row.protocol) + ' 节点二维码'"
            :account="selectedUser?.name"
          />
        </div>
      </div>
      <small v-if="copied === 'manual'">请使用系统复制快捷键。</small>
    </div>
  </section>
</template>
