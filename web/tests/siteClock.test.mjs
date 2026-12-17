import test from 'node:test';
import assert from 'node:assert/strict';
import { DEFAULT_TZ_OFFSET_MINUTES, siteDate, siteDay } from '../src/domain/siteClock.ts';

test('the default offset is UTC+8', () => {
  assert.equal(DEFAULT_TZ_OFFSET_MINUTES, 480);
});

test('an early-moment in UTC+8 belongs to the local calendar day, not the UTC one', () => {
  // 2026-12-13 01:00（UTC+8）= 2026-12-12T17:00:00Z：按 UTC 是前一天，按站点时区是当天。
  const moment = new Date('2026-12-12T17:00:00Z');
  assert.equal(siteDate(moment, 480), '2026-12-13');
  assert.equal(siteDate(moment, 0), '2026-12-12');
  // 23:30（UTC+8）仍落在同一天。
  assert.equal(siteDate(new Date('2026-12-12T15:30:00Z'), 480), '2026-12-12');
});

test('offset 0 reproduces the plain UTC date key', () => {
  const now = new Date('2026-06-01T00:30:00Z');
  assert.equal(siteDate(now, 0), now.toISOString().slice(0, 10));
});

test('siteDay walks back whole days and reports the day of month', () => {
  const now = new Date('2026-12-12T17:00:00Z');
  assert.deepEqual(siteDay(now, 0), { date: '2026-12-13', label: 13 });
  assert.deepEqual(siteDay(now, 12), { date: '2026-12-01', label: 1 });
});
