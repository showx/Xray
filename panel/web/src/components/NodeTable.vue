<script setup>
import { ChevronRight, Server } from '@lucide/vue'
import StatePill from './StatePill.vue'
import { protocolName } from '../catalog.js'
defineProps({ nodes: Array })
</script>
<template>
  <div v-if="nodes.length" class="table-wrap node-table">
    <table>
      <thead>
        <tr>
          <th>节点</th>
          <th>协议</th>
          <th>配置版本</th>
          <th>状态</th>
          <th><span class="sr">操作</span></th>
        </tr>
      </thead>
      <tbody>
        <tr v-for="node in nodes" :key="node.id">
          <td>
            <a :href="'#/nodes/' + node.id" class="row-title"
              ><span class="tile-icon"><Server :size="17" /></span
              ><span
                ><strong>{{ node.name }}</strong
                ><small class="mono">{{ node.host }}</small></span
              ></a
            >
          </td>
          <td>
            <div class="chips">
              <span v-for="p in node.protocols" :key="p">{{ protocolName(p) }}</span>
            </div>
          </td>
          <td>
            <span class="mono">{{ node.applied_version ?? '—' }} / {{ node.desired_version ?? '—' }}</span
            ><small>已应用 / 目标</small>
          </td>
          <td><StatePill :state="node.status" /></td>
          <td>
            <a :href="'#/nodes/' + node.id" class="icon-link" :aria-label="'管理 ' + node.name"
              ><ChevronRight :size="18"
            /></a>
          </td>
        </tr>
      </tbody>
    </table>
  </div>
  <div class="empty" v-else>暂无匹配节点</div>
</template>
