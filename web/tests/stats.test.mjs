import test from 'node:test';
import assert from 'node:assert/strict';
import { heatmapColumns, xpLevel, curvePoints, weekMonday } from '../src/domain/stats.ts';

const day = (date, submissions, accepted = 0) => ({ date, submissions, accepted });

test('heatmapColumns aligns columns to Monday-started weeks and pads missing days', () => {
  // 2026-11-28 是周六；给它前 6 天的数据，网格必须从那周的周一（11-23）开始并补 empty 格。
  const days = [
    day('2026-11-28', 3, 1),
    day('2026-11-27', 1),
    day('2026-11-25', 2, 2),
  ];
  const columns = heatmapColumns(days);
  assert.ok(columns.length >= 1);
  const first = columns[0][0];
  assert.equal(first.date, '2026-11-23', 'grid starts at the Monday of the oldest week');
  assert.equal(first.empty, true, 'days without data are padded as empty cells');
  const sat = columns[0][5];
  assert.equal(sat.date, '2026-11-28');
  assert.equal(sat.accepted, 1);
  assert.equal(sat.empty, false);
  assert.equal(columns.flat().length % 7 === 0 || (columns.at(-1) ?? []).length < 7, true, 'columns hold 7 cells except the last');
});

test('weekMonday lands on a Monday (UTC)', () => {
  assert.equal(weekMonday('2026-11-28').toISOString().slice(0, 10), '2026-11-23'); // 周六 → 本周一
  assert.equal(weekMonday('2026-11-23').toISOString().slice(0, 10), '2026-11-23'); // 周一 → 自身
});

test('xpLevel thresholds, names and next-milestone math', () => {
  assert.deepEqual(xpLevel(0), { level: 1, name: '新手', current: 0, next: 100 });
  assert.deepEqual(xpLevel(99), { level: 1, name: '新手', current: 0, next: 100 });
  assert.equal(xpLevel(100).level, 2);
  assert.equal(xpLevel(100).name, '入门');
  assert.equal(xpLevel(6000).name, '传奇');
  assert.equal(xpLevel(99999).next, null, 'max level has no next milestone');
});

test('curvePoints scale ratings into the box and skip unrated entries', () => {
  const pts = curvePoints([{ rating: 0 }, { rating: 800 }, { rating: 1600 }], 640, 120, 6);
  assert.equal(pts.length, 2, 'unrated entries are skipped');
  assert.equal(pts[0].x, 6, 'first point hugs the left pad');
  assert.equal(pts.at(-1)?.x, 634, 'last point hugs the right pad');
  assert.ok(pts[0].y > pts[1].y, 'higher rating draws higher (smaller y)');
  assert.deepEqual(curvePoints([{ rating: 0 }], 640, 120), [], 'no rated points → no curve');
  const single = curvePoints([{ rating: 1200 }], 640, 120);
  assert.equal(single.length, 1);
  assert.equal(single[0].x, 320, 'a single point centers horizontally');
});
