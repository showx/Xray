<script setup>
defineProps({ loopback: Boolean, base: String })
const manualBase = defineModel({ type: String })
</script>

<template>
  <label>
    {{ loopback ? '其他设备使用的公网 HTTPS 地址（可选）' : '客户端可访问的公网 HTTPS 地址' }}
    <input v-model.trim="manualBase" type="url" placeholder="https://vpn.example.com" spellcheck="false" />
    <small v-if="manualBase && !base">请输入有效的 HTTPS 站点根地址，例如 https://vpn.example.com。</small>
    <small v-else>填写已通过 HTTPS 反向代理到本面板的公网地址，可生成跨设备使用的订阅。</small>
  </label>
</template>
