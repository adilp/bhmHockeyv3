/**
 * A game decided in a shootout. The server sends a `shootout` block on the
 * recap and a `decidedInShootout` flag on list rows; the winner's one shootout
 * goal is already in the final score, is not in `goals`, and is no player's goal.
 *
 * What is pinned here: the sanitizer accepts the block, reads a missing or
 * malformed one as "no shootout" WITHOUT dropping the result, never throws, and
 * the three texts the screens print (the header, the shootout line, the
 * outcome). Every name and number is invented.
 */
import {
  finalText,
  goalsByPeriod,
  outcomeText,
  sanitizeGameResult,
  sanitizePlayerStats,
  sanitizeRecentResults,
  scoreText,
  scorerGoalNumber,
  shootoutLine,
  youPlayedText,
} from '../../utils/gameResults';

const EVENT = '00000000-0000-0000-0000-0000000000e2';
const ALICE = '11111111-1111-4111-8111-111111111111';
const BOB = '22222222-2222-4222-8222-222222222222';

const ref = (name: string, userId: string | null = null, jersey: string | null = '11') =>
  ({ userId, displayName: name, jersey, isLoaner: false });
const line = (name: string, team: string, extra: Record<string, unknown> = {}) => ({
  player: ref(name, (extra.userId as string) ?? null), team, position: 'Skater',
  goals: 0, assists: 0, points: 0, star: null, goalsAgainst: null, saves: null, estimates: null, ...extra,
});

/** Tied 1-1 after the periods; Home (White) wins the shootout: the final is 2-1. */
function shootoutResult(): any {
  return {
    eventId: EVENT, status: 'Published',
    black: { label: 'Visitors', score: 1 }, white: { label: 'Home', score: 2 }, winner: 'White',
    periodCount: 3, videoUrl: 'https://example.test/v', videoChapters: [],
    goals: [
      { sequence: 1, team: 'Black', period: 1, periodElapsedSec: 145, blackScoreAfter: 1, whiteScoreAfter: 0,
        scorer: ref('Bob Baker', BOB), assists: [], assistsRuled: true, videoOffsetSec: null },
      { sequence: 2, team: 'White', period: 3, periodElapsedSec: 598, blackScoreAfter: 1, whiteScoreAfter: 1,
        scorer: ref('Alice Able', ALICE), assists: [], assistsRuled: true, videoOffsetSec: null },
    ],
    stars: [],
    blackLines: [line('Bob Baker', 'Black', { userId: BOB, goals: 1, points: 1 }),
      line('Gary Goal', 'Black', { position: 'Goalie', goalsAgainst: 1 })],
    whiteLines: [line('Alice Able', 'White', { userId: ALICE, goals: 1, points: 1 })],
    notes: [], estimateDisclaimer: null, updatedAt: '2026-12-01T00:00:00Z',
    shootout: { winner: 'White', scorer: ref('Alice Able', ALICE), videoOffsetSec: 3120 },
  };
}

const withShootout = (shootout: unknown) => ({ ...shootoutResult(), shootout });

describe('sanitizeGameResult: the shootout block', () => {
  it('present: kept, with the scorer as a goal\'s scorer is', () => {
    const r = sanitizeGameResult(shootoutResult(), EVENT)!;
    expect(r.shootout).toEqual({
      winner: 'White',
      scorer: { userId: ALICE, displayName: 'Alice Able', jersey: '11', isLoaner: false },
      videoOffsetSec: 3120,
    });
    // the same person, sanitized the same way, as on her goal in the periods
    expect(r.shootout!.scorer).toEqual(r.goals[1].scorer);
  });

  it('the rest of the answer is the periods\' own: the final score is one higher than the goals list', () => {
    const r = sanitizeGameResult(shootoutResult(), EVENT)!;
    expect([r.white.score, r.black.score]).toEqual([2, 1]);
    expect(r.goals).toHaveLength(2);
    expect([r.goals[1].whiteScoreAfter, r.goals[1].blackScoreAfter]).toEqual([1, 1]);
    // the shooter still has ONE goal: the shootout is not counted for her anywhere
    expect(r.whiteLines[0].goals).toBe(1);
    expect(scorerGoalNumber(r.goals, r.goals[1])).toBe(1);
    expect(r.blackLines[1].goalsAgainst).toBe(1);
  });

  it('absent or null: no shootout, the result as it always was', () => {
    const raw = shootoutResult();
    delete raw.shootout;
    // without a shootout a 2-1 final is an ordinary result
    expect(sanitizeGameResult(raw, EVENT)!.shootout).toBeNull();
    expect(sanitizeGameResult(withShootout(null), EVENT)!.shootout).toBeNull();
    expect(sanitizeGameResult(withShootout(undefined), EVENT)!.shootout).toBeNull();
  });

  it('no scorer, or a scorer that is not a name: the block stays, the scorer is null', () => {
    for (const scorer of [null, undefined, 'Alice', 7, [], {}, { userId: ALICE }, { displayName: '' }, { displayName: 5 }]) {
      const r = sanitizeGameResult(withShootout({ winner: 'White', scorer, videoOffsetSec: null }), EVENT)!;
      expect(r.shootout).toEqual({ winner: 'White', scorer: null, videoOffsetSec: null });
    }
  });

  it('a scorer with no app account, no jersey, or a bad offset is still shown as far as it is known', () => {
    const r = sanitizeGameResult(
      withShootout({ winner: 'White', scorer: { displayName: 'Nora Nameonly', userId: 12, jersey: 9 }, videoOffsetSec: -4 }), EVENT)!;
    expect(r.shootout).toEqual({
      winner: 'White',
      scorer: { userId: null, displayName: 'Nora Nameonly', jersey: null, isLoaner: false },
      videoOffsetSec: null,
    });
  });

  it.each([
    ['a string', 'White'],
    ['a number', 1],
    ['true', true],
    ['a list', [{ winner: 'White' }]],
    ['an empty object', {}],
    ['a winner that is no side', { winner: 'Green', scorer: null, videoOffsetSec: null }],
    ['a lower-case winner', { winner: 'white', scorer: null, videoOffsetSec: null }],
    ['a null winner', { winner: null, scorer: ref('Alice Able', ALICE), videoOffsetSec: null }],
    ['the side that lost', { winner: 'Black', scorer: null, videoOffsetSec: null }],
  ])('malformed (%s): no shootout is shown, and the result is NOT dropped', (_name, shootout) => {
    const r = sanitizeGameResult(withShootout(shootout), EVENT);
    expect(r).not.toBeNull();
    expect(r!.shootout).toBeNull();
    expect([r!.white.score, r!.black.score, r!.goals.length]).toEqual([2, 1, 2]);
    expect(finalText(r!)).toBe('Final');
    expect(shootoutLine(r!)).toBeNull();
  });

  it('a block the score contradicts is dropped: a shootout is won by exactly its one goal', () => {
    const tied = { ...shootoutResult(), white: { label: 'Home', score: 1 }, winner: null };
    expect(sanitizeGameResult(tied, EVENT)!.shootout).toBeNull();
    const byTwo = { ...shootoutResult(), white: { label: 'Home', score: 3 } };
    expect(sanitizeGameResult(byTwo, EVENT)!.shootout).toBeNull();
    // the server's own winner field missing or contradicting it
    expect(sanitizeGameResult({ ...shootoutResult(), winner: 'Black' }, EVENT)!.shootout).toBeNull();
    expect(sanitizeGameResult({ ...shootoutResult(), winner: 'x' }, EVENT)!.shootout).toBeNull();
  });
});

describe('what the Results tab says', () => {
  const so = () => sanitizeGameResult(shootoutResult(), EVENT)!;
  const plain = () => sanitizeGameResult(withShootout(null), EVENT)!;

  it('the header: Final/SO for a shootout, Final for every other game', () => {
    expect(finalText(so())).toBe('Final/SO');
    expect(finalText(plain())).toBe('Final');
    expect(finalText({ shootout: null })).toBe('Final');
  });

  it('the shootout line: the team\'s label wins, then the scorer\'s jersey and name', () => {
    expect(shootoutLine(so())).toEqual({
      text: 'Shootout: Home wins',
      scorer: { userId: ALICE, displayName: 'Alice Able', jersey: '11', isLoaner: false },
      jerseyText: '#11',
    });
  });

  it('the shootout line: a side with no label is called Black or White', () => {
    const raw = shootoutResult();
    raw.white.label = null;
    expect(shootoutLine(sanitizeGameResult(raw, EVENT)!)!.text).toBe('Shootout: White wins');
  });

  it('the shootout line: nobody identified, or no jersey', () => {
    const none = sanitizeGameResult(withShootout({ winner: 'White', scorer: null, videoOffsetSec: null }), EVENT)!;
    expect(shootoutLine(none)).toEqual({ text: 'Shootout: Home wins', scorer: null, jerseyText: '' });
    const noJersey = sanitizeGameResult(
      withShootout({ winner: 'White', scorer: ref('Alice Able', ALICE, null), videoOffsetSec: null }), EVENT)!;
    expect(shootoutLine(noJersey)!.jerseyText).toBe('');
    expect(shootoutLine(noJersey)!.scorer!.displayName).toBe('Alice Able');
  });

  it('the shootout line carries no goal count, and there is none for an ordinary game', () => {
    const l = shootoutLine(so())!;
    expect(Object.keys(l).sort()).toEqual(['jerseyText', 'scorer', 'text']);
    expect(`${l.text} ${l.jerseyText}`).not.toMatch(/\(\d+\)/);
    expect(shootoutLine(plain())).toBeNull();
  });

  it('the shootout is never inside a period group: the groups hold only the goals of the periods', () => {
    const groups = goalsByPeriod(so().goals);
    expect(groups.map((g) => g.period)).toEqual([1, 3]);
    expect(groups.flatMap((g) => g.goals)).toHaveLength(2);
  });

  it('a player\'s outcome: Win (SO) / Loss (SO); unchanged for every other game', () => {
    expect(outcomeText(so(), 'White')).toBe('Win (SO)');
    expect(outcomeText(so(), 'Black')).toBe('Loss (SO)');
    expect(youPlayedText(so(), ALICE)).toBe('You played · Team White · Win (SO)');
    expect(youPlayedText(so(), BOB)).toBe('You played · Team Black · Loss (SO)');

    expect(youPlayedText(plain(), ALICE)).toBe('You played · Team White · Win');
    expect(youPlayedText(plain(), BOB)).toBe('You played · Team Black · Loss');
    const tie = sanitizeGameResult({ ...withShootout(null), white: { label: 'Home', score: 1 }, winner: null }, EVENT)!;
    expect(youPlayedText(tie, ALICE)).toBe('You played · Team White · Tie');
    expect(outcomeText({ winner: null, shootout: null }, 'Black')).toBe('Tie');
  });
});

describe('lists: SO beside the score', () => {
  const log = (extra: Record<string, unknown>) => ({
    userId: ALICE, firstName: 'Alice', lastName: 'Able', statsHidden: false, season: '2026',
    seasonLine: null, career: null, gamesWithoutStats: [],
    gameLog: [{ eventId: EVENT, eventDate: '2026-12-01T02:00:00Z', opponentLabel: 'Visitors', team: 'White', result: 'W',
      teamScore: 2, opponentScore: 1, goals: 1, assists: 0, points: 1, star: null, estimates: null, ...extra }],
  });

  it('the game log: the flag is kept only when it is exactly true', () => {
    expect(sanitizePlayerStats(log({ decidedInShootout: true }), ALICE)!.gameLog[0].decidedInShootout).toBe(true);
    for (const v of [false, undefined, null, 'true', 1, {}, []]) {
      expect(sanitizePlayerStats(log({ decidedInShootout: v }), ALICE)!.gameLog[0].decidedInShootout).toBe(false);
    }
    // an older server sends no such member
    expect(sanitizePlayerStats(log({}), ALICE)!.gameLog[0].decidedInShootout).toBe(false);
  });

  it('the game log: a tied row cannot have been decided in a shootout', () => {
    const tied = sanitizePlayerStats(log({ decidedInShootout: true, teamScore: 1, opponentScore: 1 }), ALICE)!.gameLog[0];
    expect([tied.result, tied.decidedInShootout]).toEqual(['T', false]);
  });

  it('recent results: the flag, missing means false, never on a tie', () => {
    const row = (extra: Record<string, unknown>) => ({
      eventId: EVENT, eventDate: '2026-12-01T02:00:00Z', eventName: 'Sample game',
      black: { label: null, score: 1 }, white: { label: null, score: 2 }, ...extra,
    });
    const list = sanitizeRecentResults([
      row({ decidedInShootout: true }), row({}), row({ decidedInShootout: 'yes' }),
      row({ decidedInShootout: true, white: { label: null, score: 1 } }),
    ]);
    expect(list.map((r) => r.decidedInShootout)).toEqual([true, false, false, false]);
  });

  it('the score text', () => {
    expect(scoreText(4, 3, true)).toBe('4–3 SO');
    expect(scoreText(4, 3, false)).toBe('4–3');
    expect(scoreText(4, 3, undefined)).toBe('4–3');
  });
});

// ---------------------------------------------------------------------- fuzz

const JUNK: unknown[] = [
  undefined, null, 0, -1, 1.5, NaN, Infinity, -Infinity, Number.MAX_SAFE_INTEGER, '', 'x', 'Green', 'Black', 'White',
  true, false, [], [null], {}, { x: { y: [1, 'z'] } }, { winner: 'Black' }, { winner: 'White', scorer: 7 }, () => 1,
];

function paths(v: unknown, at: (string | number)[] = []): (string | number)[][] {
  const out = [at];
  if (Array.isArray(v)) v.forEach((x, i) => out.push(...paths(x, [...at, i])));
  else if (v && typeof v === 'object') for (const [k, x] of Object.entries(v)) out.push(...paths(x, [...at, k]));
  return out;
}

function replaced(base: unknown, at: (string | number)[], value: unknown): unknown {
  if (at.length === 0) return value;
  const copy: any = JSON.parse(JSON.stringify(base));
  let o = copy;
  for (const k of at.slice(0, -1)) o = o[k];
  o[at[at.length - 1]] = value;
  return copy;
}

describe('no shootout answer can make the Results tab throw', () => {
  it('every field of a shootout result replaced by junk: never throws, and what comes back is printable', () => {
    let n = 0;
    for (const at of paths(shootoutResult())) {
      for (const junk of JUNK) {
        n++;
        const r = sanitizeGameResult(replaced(shootoutResult(), at, junk), EVENT);
        if (!r) continue;
        if (r.shootout) {
          expect(['Black', 'White']).toContain(r.shootout.winner);
          expect(r.shootout.winner).toBe(r.winner);
          expect(r.shootout.scorer === null || typeof r.shootout.scorer.displayName === 'string').toBe(true);
          expect(r.shootout.videoOffsetSec === null || r.shootout.videoOffsetSec >= 0).toBe(true);
        }
        expect(['Final', 'Final/SO']).toContain(finalText(r));
        const l = shootoutLine(r);
        expect(l === null || (typeof l.text === 'string' && typeof l.jerseyText === 'string')).toBe(true);
        expect((l !== null) === (r.shootout !== null)).toBe(true);
        outcomeText(r, 'Black'); outcomeText(r, 'White');
        youPlayedText(r, ALICE); youPlayedText(r, BOB); youPlayedText(r, null);
      }
    }
    expect(n).toBeGreaterThan(1500);
  });

  it('junk anywhere INSIDE the shootout block never drops the result', () => {
    let n = 0;
    for (const at of paths(shootoutResult().shootout)) {
      for (const junk of JUNK) {
        n++;
        const r = sanitizeGameResult(replaced(shootoutResult(), ['shootout', ...at], junk), EVENT);
        expect(r).not.toBeNull();
        expect([r!.white.score, r!.black.score, r!.goals.length]).toEqual([2, 1, 2]);
      }
    }
    expect(n).toBeGreaterThan(150);
  });
});
