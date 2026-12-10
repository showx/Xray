<script setup>
import { stateInfo } from '../catalog.js'
defineProps({ state: String })
</script>
<template>
  <span class="pill" :class="stateInfo(state)[1]"><i></i>{{ stateInfo(state)[0] }}</span>
</template>
