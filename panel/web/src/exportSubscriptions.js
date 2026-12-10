import { subscriptionLink } from './subscription.js'

export async function downloadSubscriptions(users, base) {
  if (!users.length) throw new Error('请先选择需要导出的账号')
  if (!base) throw new Error('请填写有效的订阅地址')

  const header = ['账号名称', '备注', '状态', 'Clash Meta 订阅链接', 'v2rayN 订阅链接']
  const rows = [header.map(value => ({ value, fontWeight: 'bold', backgroundColor: '#DDEAE7' }))]
  for (const user of users) {
    if (!user.token) throw new Error('账号“' + user.name + '”缺少订阅凭据，请刷新后重试')
    rows.push([
      user.name,
      user.remark || '',
      user.enabled ? '启用' : '停用',
      subscriptionLink(base, user.token, 'clash'),
      subscriptionLink(base, user.token, 'v2rayn'),
    ])
  }

  const { default: writeExcelFile } = await import('write-excel-file/browser')
  const sheet = {
    sheet: '账号与订阅',
    stickyRowsCount: 1,
    columns: [24, 36, 10, 82, 82].map(width => ({ width })),
  }
  // The panel's Content Security Policy allows only same-origin scripts and workers.
  await writeExcelFile(rows, sheet, { worker: false }).toFile('账号订阅链接.xlsx')
}
