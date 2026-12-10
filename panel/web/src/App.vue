<script setup>
import { computed, onMounted, onUnmounted, ref, watch } from 'vue'
import {
  Activity,
  ArrowLeft,
  ArrowUpRight,
  Check,
  ChevronRight,
  CircleAlert,
  ClipboardList,
  Layers3,
  LayoutDashboard,
  LogOut,
  Menu,
  Plus,
  RefreshCw,
  Search,
  Server,
  Settings,
  ShieldCheck,
  Users,
  X,
} from '@lucide/vue'
import { api } from './api.js'
import { jobNames, protocolName } from './catalog.js'
import { formatBytes } from './traffic.js'
import SessionForm from './components/SessionForm.vue'
import NodeEditor from './components/NodeEditor.vue'
import UserEditor from './components/UserEditor.vue'
import BatchUserEditor from './components/BatchUserEditor.vue'
import SubscriptionExport from './components/SubscriptionExport.vue'
import NodeTable from './components/NodeTable.vue'
import JobsTable from './components/JobsTable.vue'
import StatePill from './components/StatePill.vue'
import NodeLinks from './components/NodeLinks.vue'

const menu = [
  { id: 'overview', name: '运行概览', icon: LayoutDashboard },
  { id: 'nodes', name: '节点管理', icon: Server },
  { id: 'users', name: '账号与订阅', icon: Users },
  { id: 'jobs', name: '任务记录', icon: ClipboardList },
]
const getRoute = () => (window.location.hash.replace(/^#\/?/, '') || 'overview').split('/')
const route = ref(getRoute()),
  navOpen = ref(false)
const active = computed(() => route.value[0])
const label = computed(() => menu.find((m) => m.id === active.value)?.name || '控制台设置')
const detail = computed(() => route.value[1])
const isNew = computed(() => detail.value === 'new')
const session = ref(null),
  startupError = ref(''),
  loadError = ref('')
const nodes = ref([]),
  users = ref([]),
  jobs = ref([]),
  loaded = ref(false)
const busy = ref(false),
  refreshing = ref(false),
  notice = ref(null),
  seenAt = ref('')
const filter = ref(''),
  stateFilter = ref(''),
  titleInput = ref(''),
  subscriptionTitleInput = ref('')
const currentNode = computed(() => nodes.value.find((n) => String(n.id) === detail.value))
const currentUser = computed(() => users.value.find((u) => String(u.id) === detail.value))
const ready = computed(() => nodes.value.filter((n) => n.status === 'ready').length)
const activeUsers = computed(() => users.value.filter((u) => u.enabled).length)
const activeJobs = computed(
  () =>
    jobs.value.filter((j) => ['queued', 'pending', 'running', 'retrying', 'retry'].includes(j.status)).length,
)
const recentJobs = computed(() => jobs.value.slice(0, 5))
const nodeJobs = computed(() => jobs.value.filter((j) => j.node_id === currentNode.value?.id))
const filteredNodes = computed(() =>
  nodes.value.filter((n) => match(n.name, n.host) && (!stateFilter.value || n.status === stateFilter.value)),
)
const filteredUsers = computed(() =>
  users.value.filter(
    (u) =>
      match(u.name, u.remark) &&
      (!stateFilter.value || (u.enabled ? 'enabled' : 'disabled') === stateFilter.value),
  ),
)
const selectedIds = ref(new Set())
const selectedUsers = computed(() => users.value.filter((user) => selectedIds.value.has(user.id)))
const visibleSelectedCount = computed(() => filteredUsers.value.filter((user) => selectedIds.value.has(user.id)).length)
function selectVisible(checked) {
  for (const user of filteredUsers.value) {
    if (checked) selectedIds.value.add(user.id)
    else selectedIds.value.delete(user.id)
  }
}
const filteredJobs = computed(() =>
  jobs.value.filter((j) => !stateFilter.value || j.kind === stateFilter.value),
)
const summary = computed(() => [
  {
    name: '管理节点',
    count: nodes.value.length,
    unit: '台',
    icon: Server,
    detail: ready.value + ' 台就绪',
    href: '#/nodes',
    tone: 'forest',
  },
  {
    name: '启用账号',
    count: activeUsers.value,
    unit: '个',
    icon: Users,
    detail: '共 ' + users.value.length + ' 个账号',
    href: '#/users',
    tone: 'clay',
  },
  {
    name: '进行中任务',
    count: activeJobs.value,
    unit: '项',
    icon: Activity,
    detail: '查看任务记录',
    href: '#/jobs',
    tone: 'indigo',
  },
])
function match(...values) {
  const term = filter.value.trim().toLowerCase()
  return values.some((value) =>
    String(value ?? '')
      .toLowerCase()
      .includes(term),
  )
}
function go(path) {
  window.location.hash = '/' + path
}
function notify(text, good) {
  notice.value = { text, good, path: window.location.hash }
}
function onRoute() {
  if (notice.value?.path !== window.location.hash) notice.value = null
  route.value = getRoute()
  if (active.value !== 'users' || detail.value) selectedIds.value.clear()
  navOpen.value = false
  stateFilter.value = filter.value = ''
  titleInput.value = session.value?.title || ''
  subscriptionTitleInput.value = session.value?.subscription_title || ''
  window.scrollTo(0, 0)
}
let generation = 0,
  refreshTicket = 0,
  timer
function reset() {
  generation++
  refreshTicket++
  refreshing.value = busy.value = loaded.value = false
  nodes.value = []
  users.value = []
  selectedIds.value.clear()
  jobs.value = []
  loadError.value = ''
  notice.value = null
}
async function loadSession() {
  reset()
  const gen = generation
  startupError.value = ''
  try {
    const data = await api('/session')
    if (gen !== generation) return
    session.value = data
    titleInput.value = data.title || ''
    subscriptionTitleInput.value = data.subscription_title || ''
    if (data.user) await refresh()
  } catch (e) {
    if (gen === generation) startupError.value = e.message
  }
}
function expired() {
  reset()
  session.value = { user: '', setup_required: false, title: session.value?.title }
}
async function refresh(quiet = false) {
  if (!session.value?.user || (quiet && (refreshing.value || document.hidden))) return
  const ticket = ++refreshTicket
  refreshing.value = true
  try {
    const data = await Promise.all(['/nodes', '/users', '/jobs'].map((path) => api(path)))
    if (ticket !== refreshTicket) return
    nodes.value = data[0] || []
    users.value = data[1] || []
    jobs.value = [...(data[2] || [])].sort((a, b) => b.id - a.id)
    loaded.value = true
    seenAt.value = new Date().toLocaleTimeString('zh-CN', { hour12: false })
    loadError.value = ''
  } catch (e) {
    if (ticket !== refreshTicket) return
    if (e.status === 401) expired()
    else loadError.value = e.message
  } finally {
    if (ticket === refreshTicket) refreshing.value = false
  }
}
async function mutate(action, message) {
  if (busy.value) return
  busy.value = true
  notice.value = null
  try {
    await action()
    notify(message, true)
    await refresh()
  } catch (e) {
    if (e.status === 401) expired()
    else notify(e.message, false)
  } finally {
    busy.value = false
  }
}
async function saved(type, id) {
  await refresh()
  go(type + (id ? '/' + id : ''))
  notify(type === 'nodes' ? '节点草稿已保存。请部署或同步以应用更改。' : '账号已保存。', true)
}
async function batchSaved(ids) {
  if (active.value === 'users' && detail.value === 'batch' && session.value?.user) {
    go('users')
    selectedIds.value = new Set(ids)
    notify('已创建 ' + ids.length + ' 个账号。', true)
  }
  await refresh()
}
const jobConfirmation = {
  provision: '部署将安装或更新服务并重启节点进程，现有连接可能中断。',
  sync: '同步将应用最新配置，可能重启服务并中断现有连接。',
  retire: '退役将停止此节点由面板管理的服务，客户端将无法通过这些服务连接。',
}
function runJob(kind) {
  const node = currentNode.value
  if (jobConfirmation[kind] && !window.confirm(node.name + '：' + jobConfirmation[kind] + ' 继续吗？')) return
  mutate(
    () => api('/nodes/' + node.id + '/' + kind, 'POST', {}),
    '已提交「' + jobNames[kind] + '」，请查看任务记录。',
  )
}
function deleteNode() {
  const node = currentNode.value
  if (!window.confirm('删除「' + node.name + '」的面板记录？已部署的节点请先完成远端退役。')) return
  mutate(async () => {
    await api('/nodes/' + node.id, 'DELETE')
    go('nodes')
  }, '节点记录已删除。')
}
function userAction(action) {
  const u = currentUser.value
  const text = {
    rotate: '更换订阅地址后，此账号的旧地址会立即失效。',
    'rotate-credentials': '更换连接凭据并下发后，此账号的客户端需更新订阅。',
    delete: '删除后会撤销此账号，请确认已核对任务执行结果。',
  }
  if (!window.confirm(u.name + '：' + text[action] + ' 继续吗？')) return
  mutate(
    async () => {
      await api(
        '/users/' + u.id + (action === 'delete' ? '' : '/' + action),
        action === 'delete' ? 'DELETE' : 'POST',
        action === 'delete' ? undefined : {},
      )
      if (action === 'delete') go('users')
    },
    action === 'delete'
      ? '账号已删除。'
      : action === 'rotate'
        ? '订阅地址已轮换，请复制新地址。'
        : '连接凭据已更换，请核对各节点同步进度。',
  )
}
async function logout() {
  if (busy.value) return
  busy.value = true
  try {
    await api('/logout', 'POST', {})
    expired()
    go('overview')
  } catch (e) {
    notify(e.message, false)
  } finally {
    busy.value = false
  }
}
function saveSettings() {
  const settings = {
    title: titleInput.value.trim(),
    subscription_title: subscriptionTitleInput.value.trim(),
  }
  mutate(async () => {
    await api('/settings', 'PUT', settings)
    Object.assign(session.value, settings)
  }, '名称已保存。')
}
watch(
  [active, session],
  () => {
    document.title =
      (session.value?.user ? label.value + ' · ' : '') + (session.value?.title || 'Xray 控制台')
  },
  { deep: true },
)
onMounted(() => {
  window.addEventListener('hashchange', onRoute)
  loadSession()
  timer = window.setInterval(() => refresh(true), 10000)
})
onUnmounted(() => {
  window.removeEventListener('hashchange', onRoute)
  window.clearInterval(timer)
})
</script>

<template>
  <main v-if="startupError || !session" class="auth-page">
    <section class="auth-panel">
      <div class="brand">
        <span class="logo"><Layers3 /></span><b>Xray</b>
      </div>
      <p>{{ startupError || '正在连接控制面…' }}</p>
      <button v-if="startupError" @click="loadSession">重新连接</button>
    </section>
  </main>
  <SessionForm
    v-else-if="!session.user"
    :key="session.setup_required"
    :setup-required="session.setup_required"
    @authenticated="loadSession"
  />
  <div class="shell" v-else>
    <button v-if="navOpen" class="scrim" aria-label="关闭导航" @click="navOpen = false"></button>
    <aside :class="{ open: navOpen }">
      <a class="brand" href="#/overview"
        ><span class="logo"><Layers3 /></span><b>Xray<span> / 控制台</span></b></a
      >
      <nav aria-label="主导航">
        <a
          v-for="m in menu"
          :key="m.id"
          :href="'#/' + m.id"
          :class="{ active: active === m.id }"
          :aria-current="active === m.id ? 'page' : undefined"
          ><component :is="m.icon" :size="18" />{{ m.name }}</a
        >
      </nav>
      <div class="side-footer">
        <a href="#/settings" :class="{ active: active === 'settings' }"><Settings :size="17" />控制台设置</a>
        <div class="identity">
          <span class="avatar"><ShieldCheck :size="18" /></span
          ><span
            ><strong>{{ session.user }}</strong
            ><small>管理员</small></span
          ><button class="logout" :disabled="busy" @click="logout" title="退出登录" aria-label="退出登录">
            <LogOut :size="16" />
          </button>
        </div>
      </div>
    </aside>
    <div class="workspace">
      <header class="topbar">
        <button class="mobile-toggle" aria-label="打开导航" @click="navOpen = true">
          <Menu :size="19" /></button
        ><span class="site-title">{{ session.title || 'Xray 集群面板' }}</span
        ><ChevronRight :size="13" /><strong>{{ label }}</strong
        ><span class="spacer"></span
        ><button class="refresh" :disabled="refreshing" @click="refresh()">
          <RefreshCw :size="14" :class="{ spin: refreshing }" /><span>刷新</span>
        </button>
      </header>
      <main class="content">
        <div v-if="notice" class="notice" :class="notice.good ? 'success' : 'error'" role="status">
          <component :is="notice.good ? Check : CircleAlert" :size="17" /><span>{{ notice.text }}</span
          ><button @click="notice = null" aria-label="关闭提示"><X :size="15" /></button>
        </div>
        <div v-if="loadError" class="notice error" role="alert">
          <CircleAlert :size="16" />{{ loadError }}<button @click="refresh()">重试</button>
        </div>
        <p v-if="!loaded" class="empty">{{ loadError ? '等待重新连接' : '正在读取数据…' }}</p>
        <template v-else-if="active === 'overview'">
          <div class="page-head">
            <div>
              <h1>运行概览</h1>
              <p>
                最近刷新 <span class="mono">{{ seenAt }}</span>
              </p>
            </div>
            <a href="#/nodes/new" class="button primary"><Plus :size="17" />添加节点</a>
          </div>
          <div class="metrics">
            <a v-for="s in summary" :key="s.name" :href="s.href" class="metric" :class="s.tone"
              ><div class="metric-top">
                <span>{{ s.name }}</span
                ><component :is="s.icon" :size="21" />
              </div>
              <strong
                >{{ s.count }}<small>{{ s.unit }}</small></strong
              >
              <div class="metric-foot">{{ s.detail }}<ArrowUpRight :size="14" /></div
            ></a>
          </div>
          <section class="card">
            <div class="card-head">
              <h2>节点状态</h2>
              <a href="#/nodes" class="text-link">全部节点<ChevronRight :size="14" /></a>
            </div>
            <NodeTable v-if="nodes.length" :nodes="nodes.slice(0, 5)" />
            <div v-else class="empty">
              <Server /><strong>尚未添加节点</strong
              ><a href="#/nodes/new" class="text-link">添加第一台 VPS<ArrowUpRight :size="14" /></a>
            </div>
          </section>
          <section class="card">
            <div class="card-head">
              <h2>最近任务</h2>
              <a href="#/jobs" class="text-link">任务记录<ChevronRight :size="14" /></a>
            </div>
            <JobsTable :jobs="recentJobs" :nodes="nodes" />
          </section>
        </template>
        <template v-else-if="active === 'nodes' && !detail">
          <div class="page-head">
            <h1>节点管理</h1>
            <a href="#/nodes/new" class="button primary"><Plus :size="17" />添加节点</a>
          </div>
          <section class="card">
            <div class="card-head">
              <h2>
                节点列表 <em>{{ nodes.length }}</em>
              </h2>
            </div>
            <div class="toolbar">
              <label class="search"
                ><Search :size="16" /><input
                  v-model="filter"
                  placeholder="搜索节点名称或主机"
                  aria-label="搜索节点" /></label
              ><select v-model="stateFilter" aria-label="筛选节点状态">
                <option value="">全部状态</option>
                <option value="ready">就绪</option>
                <option value="new">待部署</option>
                <option value="pending">待处理</option>
                <option value="migration">待迁移确认</option>
                <option value="duplicate">地址重复</option>
                <option value="error">异常</option>
                <option value="retired">已退役</option>
              </select>
            </div>
            <NodeTable :nodes="filteredNodes" />
          </section>
        </template>
        <NodeEditor
          v-else-if="active === 'nodes' && (isNew || (currentNode && route[2] === 'edit'))"
          :key="detail"
          :node="currentNode"
          @saved="(id) => saved('nodes', id)"
          @unauthorized="expired"
        />
        <template v-else-if="active === 'nodes' && currentNode">
          <a class="back" href="#/nodes"><ArrowLeft :size="16" />返回节点列表</a>
          <div class="page-head">
            <div>
              <h1>{{ currentNode.name }}</h1>
              <p class="mono">{{ currentNode.host }}</p>
            </div>
            <a :href="'#/nodes/' + currentNode.id + '/edit'" class="button">编辑节点</a>
          </div>
          <section class="card">
            <div class="card-head">
              <h2>部署状态</h2>
              <StatePill :state="currentNode.status" />
            </div>
            <div class="card-body stack">
              <dl class="facts">
                <div>
                  <dt>发布到订阅</dt>
                  <dd>{{ currentNode.enabled ? '已启用' : '已关闭' }}</dd>
                </div>
                <div>
                  <dt>已应用版本 / 目标版本</dt>
                  <dd class="mono">{{ currentNode.applied_version }} / {{ currentNode.desired_version }}</dd>
                </div>
                <div>
                  <dt>SSH</dt>
                  <dd class="mono">{{ currentNode.ssh_user }} · {{ currentNode.ssh_port }}</dd>
                </div>
                <div>
                  <dt>已选协议</dt>
                  <dd>
                    <span class="chips"
                      ><span v-for="p in currentNode.protocols" :key="p">{{ protocolName(p) }}</span></span
                    >
                  </dd>
                </div>
              </dl>
              <p v-if="currentNode.last_error" class="notice error">{{ currentNode.last_error }}</p>
              <div class="actions">
                <button
                  v-for="kind in ['provision', 'sync', 'check']"
                  :key="kind"
                  :disabled="busy"
                  :class="{ primary: kind === 'provision' }"
                  @click="runJob(kind)"
                >
                  {{ jobNames[kind] }}
                </button>
              </div>
            </div>
          </section>
          <NodeLinks :key="currentNode.id" :node="currentNode" :users="users" @unauthorized="expired" />
          <section class="card">
            <div class="card-head"><h2>该节点的任务</h2></div>
            <JobsTable :jobs="nodeJobs" :nodes="nodes" />
          </section>
          <section class="card">
            <div class="card-head"><h2>节点退役</h2></div>
            <div class="card-body stack">
              <p class="help">
                退役任务会停止此节点由面板管理的服务。已部署节点需先成功退役，再删除面板记录。
              </p>
              <div class="actions">
                <button
                  class="danger"
                  :disabled="busy || currentNode.status === 'retired'"
                  @click="runJob('retire')"
                >
                  退役节点</button
                ><button :disabled="busy" @click="deleteNode">删除记录</button>
              </div>
            </div>
          </section>
        </template>
        <template v-else-if="active === 'users' && !detail">
          <div class="page-head user-list-head">
            <h1>账号与订阅</h1>
            <div class="actions">
              <a href="#/users/batch" class="button"><Users :size="17" />批量创建账号</a>
              <a href="#/users/new" class="button primary"><Plus :size="17" />创建账号</a>
            </div>
          </div>
          <section class="card">
            <div class="card-head">
              <h2>
                账号列表 <em>{{ users.length }}</em>
              </h2>
            </div>
            <div class="toolbar">
              <label class="search"
                ><Search :size="16" /><input
                  v-model="filter"
                  placeholder="搜索账号或备注"
                  aria-label="搜索账号" /></label
              ><select v-model="stateFilter" aria-label="筛选账号状态">
                <option value="">全部状态</option>
                <option value="enabled">启用</option>
                <option value="disabled">停用</option>
              </select>
            </div>
            <div class="selection-bar">
              <label class="check-label">
                <input type="checkbox" :disabled="!filteredUsers.length"
                  :checked="filteredUsers.length > 0 && visibleSelectedCount === filteredUsers.length"
                  :indeterminate="visibleSelectedCount > 0 && visibleSelectedCount < filteredUsers.length"
                  @change="selectVisible($event.target.checked)" />
                全选当前结果
              </label>
              <span class="count">已选 {{ selectedUsers.length }} 个账号<span v-if="selectedUsers.length > visibleSelectedCount">（{{ selectedUsers.length - visibleSelectedCount }} 个未显示）</span></span>
              <button v-if="selectedUsers.length" class="clear-selection" @click="selectedIds.clear()">清空选择</button>
              <SubscriptionExport :users="selectedUsers" :public-url="session.public_url" />
            </div>
            <div v-if="filteredUsers.length" class="table-wrap user-table">
              <table>
                <thead>
                  <tr>
                    <th>账号</th>
                    <th>备注</th>
                    <th>状态</th>
                    <th>累计流量</th>
                    <th>操作</th>
                  </tr>
                </thead>
                <tbody>
                  <tr v-for="u in filteredUsers" :key="u.id">
                    <td>
                      <div class="account-name">
                        <input v-model="selectedIds" type="checkbox" :value="u.id" :aria-label="'选择账号 ' + u.name" />
                        <a :href="'#/users/' + u.id" class="row-title"><strong>{{ u.name }}</strong></a>
                      </div>
                    </td>
                    <td class="user-remark">{{ u.remark || '—' }}</td>
                    <td>
                      <span class="pill" :class="u.enabled ? 'green' : 'muted'"
                        ><i></i>{{ u.enabled ? '启用' : '停用' }}</span
                      >
                    </td>
                    <td class="user-usage">
                      <template v-if="u.traffic">
                        <strong><span class="mobile-only">累计 </span>{{ formatBytes(u.traffic.upload_bytes + u.traffic.download_bytes) }}</strong>
                        <small>上传 {{ formatBytes(u.traffic.upload_bytes) }} · 下载 {{ formatBytes(u.traffic.download_bytes) }}</small>
                      </template>
                      <span v-else class="count"><span class="mobile-only">流量 · </span>等待采集</span>
                    </td>
                    <td>
                      <a class="text-link" :href="'#/users/' + u.id">账号详情<ChevronRight :size="14" /></a>
                    </td>
                  </tr>
                </tbody>
              </table>
            </div>
            <div v-else class="empty">暂无匹配账号</div>
          </section>
        </template>
        <BatchUserEditor v-else-if="active === 'users' && detail === 'batch'"
          @saved="batchSaved" @unauthorized="expired" />
        <UserEditor
          v-else-if="active === 'users' && (isNew || currentUser)"
          :key="detail"
          :user="currentUser"
          :public-url="session.public_url"
          :busy="busy"
          @saved="(id) => saved('users', id)"
          @action="userAction"
          @unauthorized="expired"
        />
        <template v-else-if="active === 'jobs'"
          ><div class="page-head"><h1>任务记录</h1></div>
          <section class="card">
            <div class="card-head">
              <h2>
                执行队列 <em>{{ jobs.length }}</em>
              </h2>
              <select v-model="stateFilter" aria-label="筛选任务类型">
                <option value="">全部类型</option>
                <option v-for="(name, kind) in jobNames" :key="kind" :value="kind">{{ name }}</option>
              </select>
            </div>
            <JobsTable :jobs="filteredJobs" :nodes="nodes" /></section
        ></template>
        <template v-else-if="active === 'settings'"
          ><div class="page-head"><h1>控制台设置</h1></div>
          <form class="card" @submit.prevent="saveSettings">
            <div class="card-head"><h2>站点信息</h2></div>
            <div class="card-body stack">
              <label>控制台名称<input v-model.trim="titleInput" required maxlength="80" /></label>
              <label>Clash 订阅名称<input v-model.trim="subscriptionTitleInput" required maxlength="80" />
                <small>所有账号共用。支持订阅命名的客户端会在导入时显示此名称。</small>
              </label>
              <div><button class="primary" :disabled="busy">保存名称</button></div>
            </div>
          </form></template
        >
        <div v-else class="empty">
          找不到这条记录。<a :href="active === 'users' ? '#/users' : '#/overview'" class="text-link"
            >返回控制台</a
          >
        </div>
      </main>
    </div>
  </div>
</template>
