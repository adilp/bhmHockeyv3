import * as fs from 'fs';
import * as path from 'path';
import { leagueErrorDetail } from '../../utils/league';

describe('leagueErrorDetail', () => {
  it("shows the error's own message", () => {
    expect(leagueErrorDetail(new TypeError("Cannot read property 'find' of undefined"))).toBe("Cannot read property 'find' of undefined");
  });

  it('falls back when there is no message', () => {
    expect(leagueErrorDetail(new Error('   '))).toBe('Unknown error');
    expect(leagueErrorDetail(undefined)).toBe('Unknown error');
    expect(leagueErrorDetail({})).toBe('Unknown error');
  });

  it('accepts a thrown string', () => {
    expect(leagueErrorDetail('boom')).toBe('boom');
  });
});

describe('league routes', () => {
  // Expo Router wraps a route in the ErrorBoundary it exports: without it, a
  // failure while drawing leaves a blank screen until the app is restarted.
  const LEAGUE = path.resolve(__dirname, '..', '..', 'app', 'organizations', '[id]', 'league');
  const routes = (dir: string): string[] =>
    fs.readdirSync(dir, { withFileTypes: true }).flatMap((e) =>
      e.isDirectory() ? routes(path.join(dir, e.name)) : e.name.endsWith('.tsx') ? [path.join(dir, e.name)] : []);

  it.each(routes(LEAGUE).map((f) => [path.relative(LEAGUE, f), f]))('%s exports the league ErrorBoundary', (_name, file) => {
    expect(fs.readFileSync(file, 'utf8')).toMatch(/export \{ LeagueErrorBoundary as ErrorBoundary \} from '[./]+components\/league';/);
  });
});
