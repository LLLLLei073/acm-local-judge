// 提交时间的短格式（月/日 时:分，中文区域设置）；没有时间时显示「—」。
// 被管理端提交历史与选手端提交记录共用。
export const fmtTime = (iso: string | null | undefined): string =>
  iso ? new Date(iso).toLocaleString('zh-CN', { month: 'numeric', day: 'numeric', hour: '2-digit', minute: '2-digit' }) : '—';
