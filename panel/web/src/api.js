export async function api(path, method = 'GET', body) {
  const options = {
    method,
    credentials: 'same-origin',
    cache: 'no-store',
    headers: { Accept: 'application/json' },
  }
  if (body !== undefined) {
    options.headers['Content-Type'] = 'application/json'
    options.body = JSON.stringify(body)
  }
  const response = await fetch('/api' + path, options)
  const raw = await response.text()
  let data
  if (raw) {
    try {
      data = JSON.parse(raw)
    } catch {
      throw new Error('控制面返回了无法读取的响应，请检查服务状态。')
    }
  }
  if (!response.ok) {
    const error = new Error(data?.error || '请求失败（HTTP ' + response.status + '）')
    error.status = response.status
    throw error
  }
  return data
}
