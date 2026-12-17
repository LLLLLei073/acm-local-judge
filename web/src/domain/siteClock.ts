// 站点时区下的日历计算：与后端 SiteClock 共用同一个 UTC 偏移量（分钟，默认 +480 = UTC+8）。
// 「日 / 连续打卡 / 每日一题 / 周目标」在前后端都从这里取日期键；此前全站按 UTC 自然日切分，
// 在 UTC+8 下凌晨 0–8 点的提交会算到前一天。算法是「UTC 时刻 + 偏移」再取 ISO 日期，与浏览器时区无关。
// 本模块被 node --test 直接加载（web/tests/siteClock.test.mjs），只做自包含计算。
export const DEFAULT_TZ_OFFSET_MINUTES = 480;

export function siteDate(now: Date, offsetMinutes = DEFAULT_TZ_OFFSET_MINUTES): string {
  return new Date(now.getTime() + offsetMinutes * 60_000).toISOString().slice(0, 10);
}

// 从今天往前数 offsetDays 的那一天：返回日期键与「几号」（打卡日历这类最近 N 天的列表用）。
export function siteDay(now: Date, offsetDays: number, offsetMinutes = DEFAULT_TZ_OFFSET_MINUTES): { date: string; label: number } {
  const date = siteDate(new Date(now.getTime() - offsetDays * 86_400_000), offsetMinutes);
  return { date, label: Number(date.slice(8, 10)) };
}
