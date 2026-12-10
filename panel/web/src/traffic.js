const units = ['B', 'KiB', 'MiB', 'GiB', 'TiB', 'PiB', 'EiB']
const number = new Intl.NumberFormat('zh-CN', { maximumFractionDigits: 2 })

export function formatBytes(bytes) {
  let unit = 0
  while (bytes >= 1024 && unit < units.length - 1) {
    bytes /= 1024
    unit++
  }
  return number.format(bytes) + ' ' + units[unit]
}
