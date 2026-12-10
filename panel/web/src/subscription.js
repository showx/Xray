import { computed, ref } from 'vue'

function localOnly(hostname) {
  const host = hostname.toLowerCase().replace(/\.$/, '')
  return host === 'localhost' || host.endsWith('.localhost') || host.startsWith('127.') ||
    ['0.0.0.0', '[::]', '[::1]'].includes(host) || /^\[::ffff:7f[\da-f]{2}:/.test(host)
}

export function useSubscriptionBase(publicUrl) {
  const loopback = localOnly(window.location.hostname)
  const manualBase = ref('')
  const needsBase = computed(() => !publicUrl.value && (window.location.protocol !== 'https:' || loopback))
  const base = computed(() => {
    if (!publicUrl.value && loopback && !manualBase.value) return window.location.origin
    const raw = publicUrl.value || (needsBase.value ? manualBase.value : window.location.origin)
    try {
      const url = new URL(raw)
      if (url.protocol === 'https:' && !url.username && !url.password &&
          !url.search && !url.hash && url.pathname === '/') return url.origin
    } catch {
      // An incomplete address cannot be used in a subscription.
    }
    return ''
  })
  const localBase = computed(() => base.value && localOnly(new URL(base.value).hostname))
  return { loopback, manualBase, needsBase, base, localBase }
}

export function subscriptionLink(base, token, format) {
  return base && token ? base + '/sub/' + encodeURIComponent(token) + '?format=' + format : ''
}
