<script setup>
import { ref, useId, watch } from 'vue'
import { QrCode, X } from '@lucide/vue'
import QRCode from 'qrcode'

const props = defineProps({ value: String, title: String, account: String })
const headingId = useId()
const dialog = ref(null)
const image = ref('')
const error = ref('')

function close() {
  if (dialog.value?.open) dialog.value.close()
  image.value = error.value = ''
}

watch([() => props.value, () => props.title, () => props.account], close)

async function show() {
  const value = props.value
  if (!value) return
  dialog.value.showModal()
  try {
    const url = await QRCode.toDataURL(value, { errorCorrectionLevel: 'M', margin: 4, scale: 8 })
    if (dialog.value?.open && value === props.value) image.value = url
  } catch {
    if (dialog.value?.open && value === props.value) error.value = '无法生成二维码，请复制链接导入。'
  }
}
</script>

<template>
  <button type="button" :disabled="!value" :aria-label="title" aria-haspopup="dialog" @click="show">
    <QrCode :size="16" />二维码
  </button>
  <Teleport to="body">
    <dialog ref="dialog" class="qr-dialog" :aria-labelledby="headingId" @click.self="close" @close="close">
      <div class="qr-panel">
        <div class="qr-heading">
          <h2 :id="headingId">{{ title }}</h2>
          <button type="button" autofocus aria-label="关闭二维码" @click="close"><X :size="18" /></button>
        </div>
        <p class="qr-account">账号：{{ account }}</p>
        <p v-if="error" class="notice error" role="alert">{{ error }}</p>
        <template v-else-if="image">
          <img :src="image" :alt="title" />
          <p class="qr-hint">使用客户端的扫一扫功能导入。</p>
        </template>
      </div>
    </dialog>
  </Teleport>
</template>
