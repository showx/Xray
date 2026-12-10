<script setup>
import { ref, toRef } from 'vue'
import { Download } from '@lucide/vue'
import { downloadSubscriptions } from '../exportSubscriptions.js'
import { useSubscriptionBase } from '../subscription.js'
import SubscriptionBaseField from './SubscriptionBaseField.vue'

const props = defineProps({ users: { type: Array, required: true }, publicUrl: String })
const { loopback, manualBase, needsBase, base, localBase } = useSubscriptionBase(toRef(props, 'publicUrl'))
const dialog = ref(null)
const exporting = ref(false)
const error = ref('')

function show() {
  error.value = ''
  dialog.value.showModal()
}
async function download() {
  if (exporting.value || !base.value || !props.users.length) return
  error.value = ''
  exporting.value = true
  try {
    await downloadSubscriptions(props.users, base.value)
    dialog.value?.close()
  } catch (e) {
    error.value = e.message || '导出失败，请重试。'
  } finally {
    exporting.value = false
  }
}
</script>

<template>
  <button type="button" :disabled="!users.length || exporting" aria-haspopup="dialog" @click="show">
    <Download :size="16" />导出订阅到 Excel
  </button>
  <Teleport to="body">
    <dialog ref="dialog" class="export-dialog" aria-labelledby="export-title">
      <form class="card-body stack" @submit.prevent="download">
        <h2 id="export-title">导出订阅到 Excel</h2>
        <p>将导出 {{ users.length }} 个账号的 Clash Meta 和 v2rayN 个人订阅链接。</p>
        <SubscriptionBaseField v-if="needsBase" v-model="manualBase" :loopback="loopback" :base="base" />
        <p v-if="localBase" class="notice">当前订阅地址仅限本机使用。</p>
        <p v-if="error" class="notice error" role="alert">{{ error }}</p>
        <div class="actions">
          <button class="primary" :disabled="exporting || !base || !users.length">
            <Download :size="16" />{{ exporting ? '正在生成…' : '下载 Excel' }}
          </button>
          <button type="button" @click="dialog.close()">取消</button>
        </div>
      </form>
    </dialog>
  </Teleport>
</template>
