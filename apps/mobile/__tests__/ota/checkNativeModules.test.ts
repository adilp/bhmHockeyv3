import * as fs from 'fs';
import * as os from 'os';
import * as path from 'path';
import { collectNativeModules, diffNativeModules } from '../../scripts/check-native-modules';

const roots: string[] = [];
afterAll(() => roots.forEach((root) => fs.rmSync(root, { recursive: true, force: true })));

/** Writes `files` (relative path -> contents; objects become JSON) under a fresh temp dir. */
function tree(files: Record<string, string | object>): string {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'native-modules-'));
  roots.push(root);
  for (const [rel, contents] of Object.entries(files)) {
    const file = path.join(root, rel);
    fs.mkdirSync(path.dirname(file), { recursive: true });
    fs.writeFileSync(file, typeof contents === 'string' ? contents : JSON.stringify(contents));
  }
  return root;
}

const pkg = (name: string, version: string, extra: object = {}) => ({ name, version, ...extra });

describe('collectNativeModules', () => {
  it('finds native packages through the installed graph, wherever yarn put them', () => {
    const root = tree({
      'apps/mobile/package.json': pkg('app', '1.0.0', {
        dependencies: { 'pod-lib': '*', 'js-lib': '*', 'gradle-lib': '*' },
        optionalDependencies: { 'not-installed': '*' },
      }),
      // hoisted to the repo root, native through a podspec
      'node_modules/pod-lib/package.json': pkg('pod-lib', '1.2.0'),
      'node_modules/pod-lib/PodLib.podspec': '',
      // pure JavaScript, but pulls in an Expo module transitively
      'node_modules/js-lib/package.json': pkg('js-lib', '3.0.0', {
        dependencies: { 'expo-thing': '*', 'gradle-lib': '*' },
        exports: { '.': './index.js' },
      }),
      'node_modules/expo-thing/package.json': pkg('expo-thing', '5.0.1', { exports: { '.': './index.js' } }),
      'node_modules/expo-thing/expo-module.config.json': '{}',
      // the app gets its own nested copy; js-lib resolves the hoisted older one
      'apps/mobile/node_modules/gradle-lib/package.json': pkg('gradle-lib', '2.0.0'),
      'apps/mobile/node_modules/gradle-lib/android/build.gradle': '',
      'node_modules/gradle-lib/package.json': pkg('gradle-lib', '1.0.0'),
      'node_modules/gradle-lib/android/build.gradle': '',
      // installed but unreachable from the app
      'node_modules/stray-native/package.json': pkg('stray-native', '9.9.9'),
      'node_modules/stray-native/Stray.podspec': '',
    });

    expect(collectNativeModules(path.join(root, 'apps/mobile'))).toEqual({
      'expo-thing': '5.0.1',
      'gradle-lib': '1.0.0, 2.0.0',
      'pod-lib': '1.2.0',
    });
  });

  it('refuses to answer from an incomplete install', () => {
    const root = tree({
      'apps/mobile/package.json': pkg('app', '1.0.0', { dependencies: { missing: '*' } }),
    });
    expect(() => collectNativeModules(path.join(root, 'apps/mobile'))).toThrow(/missing/);
  });
});

describe('diffNativeModules', () => {
  it('finds nothing when the native modules are those of the store build', () => {
    const modules = { expo: '54.0.32', 'react-native': '0.81.5' };
    expect(diffNativeModules(modules, { ...modules })).toEqual({ added: [], changed: [], removed: [] });
  });

  it('reports added, changed and removed packages separately', () => {
    const baseline = { expo: '54.0.32', 'expo-calendar': '15.0.0', 'react-native': '0.81.5' };
    const current = { expo: '54.0.33', 'react-native': '0.81.5', 'react-native-maps': '1.20.0' };
    expect(diffNativeModules(baseline, current)).toEqual({
      added: [{ name: 'react-native-maps', version: '1.20.0' }],
      changed: [{ name: 'expo', from: '54.0.32', to: '54.0.33' }],
      removed: [{ name: 'expo-calendar', version: '15.0.0' }],
    });
  });
});
