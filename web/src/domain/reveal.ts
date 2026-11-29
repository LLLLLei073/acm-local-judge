// 滚榜（揭榜仪式）序列计算：封榜前公开榜 → 最终榜，按冻结榜从末位往上逐队揭晓，
// 每步把该队的排名键换成揭榜后的真实键并整体重排，记录名次移动。纯函数，便于单测。

export interface RevealRow {
  userId: string;
  name: string;
  solved: number;
  penalty: number;
  lastAcAt?: string | null;
  cells?: { accepted?: boolean; frozen?: boolean; attempts?: number }[];
}
export interface RevealMove {
  userId: string;
  name: string;
  from: number; // 揭晓前在该队处理时刻的名次（1 起）
  to: number; // 揭晓后的名次（1 起）
  gained: number; // 封榜后新增的 AC 题数
}
export interface RevealFrame {
  order: string[]; // 当前列表的 userId 顺序
  move: RevealMove | null; // 本步的移动；首帧为 null（未揭榜的初始冻结榜）
}

const sortRows = (rows: RevealRow[]) =>
  [...rows].sort((a, b) =>
    b.solved !== a.solved ? b.solved - a.solved
      : a.penalty !== b.penalty ? a.penalty - b.penalty
        : (a.lastAcAt ?? "9999").localeCompare(b.lastAcAt ?? "9999"));

// 某队封榜后新增的 AC 数：即揭榜后 solved 与封榜前 solved 之差（solved 只增不减）。
const gainedFor = (frozen: RevealRow | undefined, final: RevealRow | undefined) => {
  if (!frozen || !final) return 0;
  return Math.max(0, final.solved - frozen.solved);
};

// 处理序列按冻结榜从末位到首位的 userId 排列；每步把对应队换成最终键后整体重排，
// 记录其名次移动。全部处理完毕时列表即最终榜。
export function revealSequence(frozenRows: RevealRow[], finalRows: RevealRow[]): { moves: RevealMove[]; frames: RevealFrame[] } {
  const finalByKey = new Map(finalRows.map(r => [r.userId, r]));
  let list: RevealRow[] = sortRows(frozenRows);
  const frames: RevealFrame[] = [{ order: list.map(r => r.userId), move: null }];
  const moves: RevealMove[] = [];
  const order = list.map(r => r.userId); // 冻结榜从首到末
  for (let i = order.length - 1; i >= 0; i--) {
    const userId = order[i];
    const finalRow = finalByKey.get(userId);
    if (!finalRow) continue;
    const from = list.findIndex(r => r.userId === userId) + 1;
    const next = list.map(r => (r.userId === userId ? finalRow : r));
    const sorted = sortRows(next);
    const to = sorted.findIndex(r => r.userId === userId) + 1;
    const move: RevealMove = { userId, name: finalRow.name || "已匿名", from, to, gained: gainedFor(list.find(r => r.userId === userId), finalRow) };
    moves.push(move);
    list = sorted;
    frames.push({ order: list.map(r => r.userId), move });
  }
  return { moves, frames };
}
