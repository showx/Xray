<script setup>
import { nextTick, ref, toRef, watch } from 'vue'
import { ArrowLeft, Copy, Save } from '@lucide/vue'
import { api } from '../api.js'
import { formatBytes } from '../traffic.js'
import LinkQr from './LinkQr.vue'
import { subscriptionLink, useSubscriptionBase } from '../subscription.js'
import SubscriptionBaseField from './SubscriptionBaseField.vue'
const props = defineProps({ user: Object, busy: Boolean, publicUrl: String })
const emit = defineEmits(['saved', 'action', 'unauthorized'])
const form = ref({
  name: props.user?.name || '',
  remark: props.user?.remark || '',
  enabled: props.user?.enabled ?? true,
})
const uuid = ref(''),
  saving = ref(false),
  error = ref(''),
  copied = ref('')
const formats = { clash: 'Clash Meta', v2rayn: 'v2rayN' }
const { loopback, manualBase, needsBase, base, localBase } = useSubscriptionBase(toRef(props, 'publicUrl'))
const link = (format) => subscriptionLink(base.value, props.user?.token, format)
watch(
  () => [props.user?.token, base.value],
  () => {
    copied.value = ''
  },
)
async function copy(format, event) {
  const input = event.currentTarget.closest('.copy-field').querySelector('input')
  try {
    await navigator.clipboard.writeText(link(format))
    copied.value = format
  } catch {
    copied.value = 'manual'
    await nextTick()
    input.focus()
    input.select()
  }
}
async function save() {
  saving.value = true
  error.value = ''
  try {
    const body = { ...form.value }
    if (!props.user && uuid.value.trim()) body.uuid = uuid.value.trim()
    const saved = await api(
      '/users' + (props.user ? '/' + props.user.id : ''),
      props.user ? 'PUT' : 'POST',
      body,
    )
    emit('saved', saved?.id || props.user?.id)
  } catch (e) {
    if (e.status === 401) emit('unauthorized')
    error.value = e.message
  } finally {
    saving.value = false
  }
}
</script>
<template>
  <a class="back" href="#/users"><ArrowLeft :size="16" />返回账号列表</a>
  <div class="page-head">
    <h1>{{ user ? user.name : '创建账号' }}</h1>
  </div>
  <section v-if="user" class="card">
    <div class="card-head">
      <h2>流量统计</h2>
      <span class="count">自开启统计起累计</span>
    </div>
    <div class="card-body">
      <template v-if="user.traffic">
        <dl class="traffic-facts">
          <div><dt>累计流量</dt><dd>{{ formatBytes(user.traffic.upload_bytes + user.traffic.download_bytes) }}</dd></div>
          <div><dt>上传</dt><dd>{{ formatBytes(user.traffic.upload_bytes) }}</dd></div>
          <div><dt>下载</dt><dd>{{ formatBytes(user.traffic.download_bytes) }}</dd></div>
        </dl>
        <small>最近采集 {{ new Date(user.traffic.sampled_at * 1000).toLocaleString('zh-CN', { hour12: false }) }}</small>
      </template>
      <p v-else class="help">等待采集</p>
    </div>
  </section>
  <form @submit.prevent="save" class="card">
    <div class="card-head"><h2>账号信息</h2></div>
    <div class="form-grid">
      <label>账号名称<input v-model.trim="form.name" required maxlength="120" /></label>
      <label
        >状态<select v-model="form.enabled">
          <option :value="true">启用</option>
          <option :value="false">停用</option>
        </select></label
      >
      <label class="wide">备注<textarea v-model="form.remark" maxlength="1024" rows="2" /></label>
      <label class="wide" v-if="!user"
        >连接 UUID（可选）<input v-model.trim="uuid" placeholder="留空自动生成" spellcheck="false"
      /></label>
      <p v-if="error" class="notice error wide" role="alert">{{ error }}</p>
      <div class="actions wide">
        <button class="primary" :disabled="saving || busy">
          <Save :size="16" />{{ saving ? '正在保存…' : '保存账号' }}
        </button>
      </div>
    </div>
  </form>
  <section class="card" v-if="user">
    <div class="card-head">
      <h2>订阅地址</h2>
      <span class="count">仅限此账号</span>
    </div>
    <div class="card-body stack">
      <p v-if="!user.enabled" class="notice">账号已停用。重新启用后可刷新订阅。</p>
      <p v-if="localBase" class="notice">当前订阅地址仅限本机使用。跨设备扫码需使用客户端可访问的 HTTPS 地址。</p>
      <SubscriptionBaseField v-if="needsBase" v-model="manualBase" :loopback="loopback" :base="base" />
      <div v-for="(name, format) in formats" :key="format" class="link-field">
        <label :for="'subscription-' + format">{{ name }}</label>
        <div class="copy-field">
          <input
            :id="'subscription-' + format"
            readonly
            :type="copied === 'manual' ? 'text' : 'password'"
            :value="link(format)"
            @focus="$event.target.select()"
            autocomplete="off"
          />
          <button
            type="button"
            :disabled="!link(format)"
            @click="copy(format, $event)"
            :aria-label="'复制 ' + format + ' 订阅'"
          >
            <Copy :size="15" />{{ copied === format ? '已复制' : '复制' }}
          </button>
          <LinkQr
            :value="user.enabled && !localBase ? link(format) : ''"
            :title="name + ' 订阅二维码'"
            :account="user.name"
          />
        </div>
      </div>
      <small v-if="copied === 'manual'">请选中地址并使用系统复制快捷键。</small>
      <div class="actions">
        <button :disabled="busy" @click="emit('action', 'rotate')">轮换订阅地址</button
        ><button :disabled="busy" @click="emit('action', 'rotate-credentials')">更换连接凭据</button>
      </div>
    </div>
  </section>
  <button v-if="user" class="danger" :disabled="busy" @click="emit('action', 'delete')">删除账号</button>
</template>
