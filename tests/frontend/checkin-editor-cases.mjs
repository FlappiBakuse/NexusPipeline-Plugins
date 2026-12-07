export const enterCheckinSettings = page => page.locator('.checkin-editor')
  .getByRole('button', { name: '游戏自动签到', exact: true }).click();
export const leaveCheckinSettings = page => page.locator('.checkin-editor')
  .getByRole('button', { name: '返回上级', exact: true }).click();
