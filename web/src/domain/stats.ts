// 统计面板的纯映射：年热力图网格、XP 定级、成长曲线坐标——不依赖 Vue/DOM。
// 被 node --test 直接加载：本文件只做自包含计算，无运行时外部导入。
export interface DayActivity { date: string; submissions: number; accepted: number }
export interface HeatCell { date: string; label: number; submissions: number; accepted: number; empty: boolean }

const fmt = (d: Date) => d.toISOString().slice(0, 10);
const parse = (s: string) => new Date(s + 'T00:00:00Z');
// 周一为一周起点（与服务端 WeekStart 同口径）。日期键由服务端按站点时区给出，这里只做按天的加减，
// 用 UTC 零点只是为了让日期运算不受浏览器时区影响。
export const weekMonday = (s: string) => { const d = parse(s); return new Date(Date.UTC(d.getUTCFullYear(), d.getUTCMonth(), d.getUTCDate() - ((d.getUTCDay() + 6) % 7))); };

// 年热力图：列=周、行=周一~周日（GitHub 风格）。输入为服务端按「今天倒序 N 天」给出的数组；
// 缺数据的日期补 empty 格；对齐到覆盖最早日期那一周的周一，最后一列到今天为止。
export function heatmapColumns(days: DayActivity[]): HeatCell[][] {
  if (!days.length) return [];
  const byDate = new Map(days.map(d => [d.date, d]));
  const start = weekMonday(days[days.length - 1].date);
  const today = parse(days[0].date);
  const columns: HeatCell[][] = [];
  let column: HeatCell[] = [];
  for (let cursor = new Date(start); cursor <= today; cursor = new Date(cursor.getTime() + 86400000)) {
    const date = fmt(cursor);
    const day = byDate.get(date);
    column.push({ date, label: cursor.getUTCDate(), submissions: day?.submissions ?? 0, accepted: day?.accepted ?? 0, empty: !day });
    if (column.length === 7) { columns.push(column); column = []; }
  }
  if (column.length) columns.push(column);
  return columns;
}

// —— 个人成长值定级：阈值与服务端 XpThresholds 一致 ——
export const XP_THRESHOLDS = [0, 100, 300, 700, 1500, 3000, 6000];
export const LEVEL_NAMES = ['新手', '入门', '进阶', '熟练', '精英', '大师', '传奇'];
export function xpLevel(xp: number): { level: number; name: string; current: number; next: number | null } {
  let level = 0;
  for (const t of XP_THRESHOLDS) if (xp >= t) level++;
  return {
    level,
    name: LEVEL_NAMES[Math.max(0, Math.min(level - 1, LEVEL_NAMES.length - 1))],
    current: XP_THRESHOLDS[level - 1] ?? 0,
    next: level < XP_THRESHOLDS.length ? XP_THRESHOLDS[level] : null,
  };
}

// 成长曲线：rating 序列投影到 SVG 坐标（x 均匀分布，y 按 min–max 缩放；未评级的点跳过）。
export function curvePoints(points: { rating: number }[], width: number, height: number, pad = 6): { x: number; y: number; rating: number }[] {
  const valid = points.filter(p => p.rating > 0);
  if (!valid.length) return [];
  const ratings = valid.map(p => p.rating);
  const min = Math.min(...ratings), max = Math.max(...ratings);
  const span = Math.max(1, max - min);
  return valid.map((p, i) => ({
    x: valid.length === 1 ? width / 2 : pad + i * (width - pad * 2) / (valid.length - 1),
    y: height - pad - (p.rating - min) * (height - pad * 2) / span,
    rating: p.rating,
  }));
}
