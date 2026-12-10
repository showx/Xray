<script setup>
import { computed, ref } from 'vue'
import { ArrowLeft, Users } from '@lucide/vue'
import { api } from '../api.js'

const emit = defineEmits(['saved', 'unauthorized'])
const limit = 100
const mode = ref('list')
const list = ref('')
const prefix = ref('')
const start = ref(1)
const count = ref(10)
const remark = ref('')
const enabled = ref(true)
const saving = ref(false)
const error = ref('')
const names = computed(() => {
  if (mode.value === 'list') return list.value.split(/\r?\n/).map((line) => line.trim()).filter(Boolean)
  if (!prefix.value || !Number.isSafeInteger(start.value) || start.value < 1 ||
      !Number.isSafeInteger(start.value + count.value) ||
      !Number.isInteger(count.value) || count.value < 1 || count.value > limit) return []
  return Array.from({ length: count.value }, (_, i) => prefix.value + String(start.value + i).padStart(3, '0'))
})

async function save() {
  if (saving.value) return
  error.value = ''
  saving.value = true
  try {
    const result = await api('/users/batch', 'POST', { names: names.value, remark: remark.value, enabled: enabled.value })
    emit('saved', result.ids)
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
  <div class="page-head"><h1>批量创建账号</h1></div>
  <form class="card" @submit.prevent="save">
    <div class="card-head"><h2>账号信息</h2><span class="count">每批最多 {{ limit }} 个</span></div>
    <div class="form-grid">
      <label>命名方式
        <select v-model="mode">
          <option value="list">粘贴账号名单</option>
          <option value="numbered">前缀加连续编号</option>
        </select>
      </label>
      <label>状态
        <select v-model="enabled">
          <option :value="true">启用</option>
          <option :value="false">停用</option>
        </select>
      </label>
      <label v-if="mode === 'list'" class="wide">账号名单
        <textarea v-model="list" required rows="6" placeholder="每行一个账号名称" spellcheck="false" />
        <small>每行一个名称，空行会跳过。遇到重名时整批取消。</small>
      </label>
      <template v-else>
        <label class="wide">名称前缀<input v-model.trim="prefix" required maxlength="125" placeholder="例如：学员-" /></label>
        <label>起始编号<input v-model.number="start" type="number" required min="1" step="1" /></label>
        <label>创建数量<input v-model.number="count" type="number" required min="1" :max="limit" step="1" /></label>
        <small class="wide" v-if="names.length">将创建 {{ names[0] }}<template v-if="names.length > 1"> 至 {{ names[names.length - 1] }}</template></small>
      </template>
      <label class="wide">统一备注（可选）<textarea v-model.trim="remark" maxlength="1024" rows="2" /></label>
      <p v-if="names.length > limit" class="notice error wide" role="alert">本次有 {{ names.length }} 个名称，请分批创建。</p>
      <p v-if="error" class="notice error wide" role="alert">{{ error }}</p>
      <div class="actions wide">
        <button class="primary" :disabled="saving || !names.length || names.length > limit">
          <Users :size="16" />{{ saving ? '正在创建…' : '创建 ' + names.length + ' 个账号' }}
        </button>
        <a class="button" href="#/users">取消</a>
      </div>
    </div>
  </form>
</template>
