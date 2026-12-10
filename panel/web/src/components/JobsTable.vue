<script setup>
import StatePill from './StatePill.vue'
import { jobNames } from '../catalog.js'
const props = defineProps({ jobs: Array, nodes: Array })
function nodeName(id) {
  return props.nodes.find((n) => n.id === id)?.name || '节点 #' + id
}
</script>
<template>
  <div v-if="jobs.length" class="table-wrap">
    <table>
      <thead>
        <tr>
          <th>任务</th>
          <th>节点</th>
          <th>配置版本</th>
          <th>执行次数</th>
          <th>状态</th>
        </tr>
      </thead>
      <tbody>
        <tr v-for="job in jobs" :key="job.id">
          <td>
            <strong>{{ jobNames[job.kind] || job.kind }}</strong
            ><small class="mono">#{{ job.id }}</small>
          </td>
          <td>{{ nodeName(job.node_id) }}</td>
          <td class="mono">{{ job.revision ?? '—' }}</td>
          <td class="mono">{{ job.attempts ?? '—' }}</td>
          <td>
            <StatePill :state="job.status" /><small v-if="job.last_error" class="row-error">{{
              job.last_error
            }}</small>
          </td>
        </tr>
      </tbody>
    </table>
  </div>
  <div class="empty" v-else>暂无任务记录</div>
</template>
