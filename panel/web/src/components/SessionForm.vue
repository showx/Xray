<script setup>
import { ref } from 'vue'
import { Layers3, ArrowRight } from '@lucide/vue'
import { api } from '../api.js'
const props = defineProps({ setupRequired: Boolean })
const emit = defineEmits(['authenticated'])
const username = ref(''),
  password = ref(''),
  repeat = ref(''),
  token = ref('')
const error = ref(''),
  busy = ref(false)
async function submit() {
  error.value = ''
  if (props.setupRequired && password.value !== repeat.value) {
    error.value = '两次输入的密码不一致。'
    return
  }
  busy.value = true
  try {
    const body = { username: username.value.trim(), password: password.value }
    if (props.setupRequired) body.setup_token = token.value.trim()
    await api(props.setupRequired ? '/setup' : '/login', 'POST', body)
    password.value = repeat.value = token.value = ''
    emit('authenticated')
  } catch (e) {
    error.value = e.message
  } finally {
    busy.value = false
  }
}
</script>
<template>
  <main class="auth-page">
    <section class="auth-panel">
      <div class="brand">
        <span class="logo"><Layers3 /></span><b>Xray<span> / 控制台</span></b>
      </div>
      <h1>{{ setupRequired ? '创建管理员' : '管理员登录' }}</h1>
      <form @submit.prevent="submit" class="stack">
        <label v-if="setupRequired"
          >初始化令牌<input v-model="token" required type="password" autocomplete="off" /><small
            >输入面板主机提供的一次性令牌。</small
          ></label
        >
        <label>管理员名称<input v-model="username" required autocomplete="username" autofocus /></label>
        <label
          >密码<input
            v-model="password"
            required
            type="password"
            :autocomplete="setupRequired ? 'new-password' : 'current-password'"
          /><small v-if="setupRequired">请输入 12 至 72 字节的密码。</small></label
        >
        <label v-if="setupRequired"
          >确认密码<input v-model="repeat" type="password" autocomplete="new-password" required
        /></label>
        <p v-if="error" class="notice error" role="alert">{{ error }}</p>
        <button class="primary" :disabled="busy">
          {{ busy ? '正在提交…' : setupRequired ? '完成初始化' : '登录控制台' }}<ArrowRight :size="16" />
        </button>
      </form>
    </section>
  </main>
</template>
