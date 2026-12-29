#!/usr/bin/env node
/**
 * Refuses an over-the-air update whose JavaScript expects native code the store
 * build lacks.
 *
 * runtimeVersion is the fixed string "1.0.0", so an update reaches every
 * installed binary. If the bundle was built against a native package the store
 * build does not contain, or a different version of one, the app crashes on
 * launch. This compares the native packages installed now with the ones the
 * current store build was made from (native-modules.baseline.json).
 *
 *   node scripts/check-native-modules.js                               check
 *   node scripts/check-native-modules.js --write --store-build 1.0.6   record a new store build
 */
const fs = require('fs');
const path = require('path');

const BASELINE_PATH = path.join(__dirname, '..', 'native-modules.baseline.json');

/**
 * @typedef {Record<string, string>} NativeModules package name -> installed version
 * @typedef {{ storeBuild: string, modules: NativeModules }} Baseline
 * @typedef {{
 *   added: { name: string, version: string }[],
 *   changed: { name: string, from: string, to: string }[],
 *   removed: { name: string, version: string }[],
 * }} NativeModuleDiff
 */

/**
 * Node's own lookup: the nearest node_modules/<name> at or above fromDir.
 * Reading package.json directly sidesteps `exports` maps that hide it from require.resolve.
 * @param {string} name
 * @param {string} fromDir
 * @returns {string | null}
 */
function findPackageDir(name, fromDir) {
  for (let dir = fromDir; ; dir = path.dirname(dir)) {
    const candidate = path.join(dir, 'node_modules', name);
    if (fs.existsSync(path.join(candidate, 'package.json'))) return fs.realpathSync(candidate);
    if (path.dirname(dir) === dir) return null;
  }
}

/**
 * The markers React Native and Expo autolinking look for: an Expo module config,
 * an iOS podspec, or an Android Gradle project.
 * @param {string} dir
 */
function isNative(dir) {
  const has = (/** @type {string} */ rel) => fs.existsSync(path.join(dir, rel));
  const hasPodspec = (/** @type {string} */ sub) =>
    has(sub) && fs.readdirSync(path.join(dir, sub)).some((f) => f.endsWith('.podspec'));
  return (
    has('expo-module.config.json') ||
    hasPodspec('.') ||
    hasPodspec('ios') ||
    has('android/build.gradle') ||
    has('android/build.gradle.kts')
  );
}

/**
 * Every native package reachable from the app's dependencies, following each
 * installed package's dependencies and optionalDependencies.
 * @param {string} mobileDir
 * @returns {NativeModules}
 */
function collectNativeModules(mobileDir) {
  /** @type {Map<string, Set<string>>} */
  const found = new Map();
  const visited = new Set();

  /** @param {string} dir */
  const visit = (dir) => {
    if (visited.has(dir)) return;
    visited.add(dir);
    const pkg = JSON.parse(fs.readFileSync(path.join(dir, 'package.json'), 'utf8'));
    if (dir !== mobileDir && isNative(dir)) {
      if (!found.has(pkg.name)) found.set(pkg.name, new Set());
      found.get(pkg.name)?.add(pkg.version);
    }
    const optional = new Set(Object.keys(pkg.optionalDependencies ?? {}));
    const deps = new Set([...Object.keys(pkg.dependencies ?? {}), ...optional]);
    for (const name of deps) {
      const depDir = findPackageDir(name, dir);
      if (depDir) visit(depDir);
      else if (!optional.has(name)) {
        throw new Error(`${pkg.name} depends on ${name}, which is not installed. Run yarn install first.`);
      }
    }
  };

  visit(fs.realpathSync(mobileDir));
  return Object.fromEntries(
    [...found.keys()].sort().map((name) => [name, [...(found.get(name) ?? [])].sort().join(', ')])
  );
}

/**
 * @param {NativeModules} baseline
 * @param {NativeModules} current
 * @returns {NativeModuleDiff}
 */
function diffNativeModules(baseline, current) {
  /** @type {NativeModuleDiff} */
  const diff = { added: [], changed: [], removed: [] };
  for (const [name, version] of Object.entries(current)) {
    if (!(name in baseline)) diff.added.push({ name, version });
    else if (baseline[name] !== version) diff.changed.push({ name, from: baseline[name], to: version });
  }
  for (const [name, version] of Object.entries(baseline)) {
    if (!(name in current)) diff.removed.push({ name, version });
  }
  return diff;
}

/** @param {string[]} argv */
function main(argv) {
  const mobileDir = path.join(__dirname, '..');
  const current = collectNativeModules(mobileDir);
  /** @type {Baseline | null} */
  const baseline = fs.existsSync(BASELINE_PATH) ? JSON.parse(fs.readFileSync(BASELINE_PATH, 'utf8')) : null;

  if (argv.includes('--write')) {
    const flag = argv.indexOf('--store-build');
    const storeBuild = flag === -1 ? baseline?.storeBuild : argv[flag + 1];
    if (!storeBuild) {
      console.error('Pass --store-build <version>, the app version of the store build this baseline describes.');
      return 1;
    }
    fs.writeFileSync(BASELINE_PATH, JSON.stringify({ storeBuild, modules: current }, null, 2) + '\n');
    console.log(`Recorded ${Object.keys(current).length} native modules for store build ${storeBuild}.`);
    return 0;
  }

  if (!baseline) {
    console.error(`No baseline at ${BASELINE_PATH}. Run with --write --store-build <version>.`);
    return 1;
  }

  const { added, changed, removed } = diffNativeModules(baseline.modules, current);
  for (const { name, version } of removed) {
    console.log(`info: ${name}@${version} is no longer installed (harmless, the binary still carries it)`);
  }
  if (added.length === 0 && changed.length === 0) {
    console.log(`OK: ${Object.keys(current).length} native modules match store build ${baseline.storeBuild}.`);
    return 0;
  }
  console.error(`Native code differs from store build ${baseline.storeBuild}; an OTA would crash it:`);
  for (const { name, version } of added) console.error(`  added    ${name}@${version}`);
  for (const { name, from, to } of changed) console.error(`  changed  ${name} ${from} -> ${to}`);
  console.error('Ship a store build first, then run with --write --store-build <its version> and commit the baseline.');
  return 1;
}

if (require.main === module) process.exit(main(process.argv.slice(2)));

module.exports = { collectNativeModules, diffNativeModules };
