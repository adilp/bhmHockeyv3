# BHM Hockey - Monorepo

## Status

Phase 4 Complete + Multi-Admin + Notification Center | Ready for Phase 5 (Waitlist)

## Tech Stack

- **Mobile**: React Native (Expo SDK 54), Expo Router, Zustand
- **API**: .NET 8, Entity Framework Core, PostgreSQL
- **Shared**: `@bhmhockey/shared` (types), `@bhmhockey/api-client` (API client)
- **Deploy**: DigitalOcean App Platform
- **Package Manager**: Yarn workspaces

## Quick Start

```bash
yarn install && yarn dev    # Install + auto-start Postgres (Docker) + API + Metro

# Or separately:
yarn db                     # Postgres 16 via docker compose (port 5433)
yarn api                    # API on port 5001 (auto-migrations)
yarn mobile                 # Metro bundler on port 8081

curl http://localhost:5001/health    # Verify API
open http://localhost:5001/swagger   # API docs
```

## Monorepo Structure

```
root/
├── apps/
│   ├── api/                 # .NET 8 API (see apps/api/CLAUDE.md)
│   └── mobile/              # React Native Expo (see apps/mobile/CLAUDE.md)
├── packages/
│   ├── shared/              # Shared TypeScript types matching backend DTOs
│   └── api-client/          # Axios client with auth interceptors
└── package.json             # Yarn workspaces config
```

## Data Flow

```
Mobile Component
  → Zustand Store Action
    → API Client (auto-adds auth header)
      → .NET Service → EF Core → PostgreSQL
        → Response flows back
          → Store updates state → Component re-renders
```

## Shared Packages

### `@bhmhockey/shared`
- TypeScript types that mirror backend DTOs exactly
- Constants: skill levels, positions, validation rules
- Import: `import { User, EventDto, SkillLevel } from '@bhmhockey/shared'`

### `@bhmhockey/api-client`
- Axios instance with auth token interceptor
- Services: `authService`, `eventService`, `organizationService`, `userService`, `notificationService`
- Auto-adds `Authorization: Bearer {token}` to all requests
- 401 responses trigger `onAuthError` callback (auto-logout)

## Cross-Cutting Gotchas

### API URLs by Platform
Set via `EXPO_PUBLIC_API_URL` in `apps/mobile/.env` (gitignored, see `apps/mobile/.env.example`); defaults to production when unset. Restart Metro after changing it.
- iOS Simulator: `http://localhost:5001/api`
- Android Emulator: `http://10.0.2.2:5001/api`
- Physical Device: `http://{YOUR_LOCAL_IP}:5001/api`
- Production (default): `https://bhmhockey-mb3md.ondigitalocean.app/api`

### Version Sync (Mobile)
EAS auto-increments `buildNumber` (iOS) and `versionCode` (Android) on production builds via `eas.json`. Do NOT manually bump those.

Only manually bump `version` (e.g., `1.0.4` → `1.0.5`) in TWO places when the user-visible version changes:
1. `apps/mobile/app.json` - `version`
2. `apps/mobile/ios/BHMHockey/Info.plist` - `CFBundleShortVersionString`

### Environment Variables
- The API does NOT use dotenv `.env` files — local config lives in `appsettings.Development.json`; production env vars are declared in `.do/app.yaml` and set in the DigitalOcean console
- `apps/mobile/.env` - `EXPO_PUBLIC_API_URL` for local dev (gitignored, see `apps/mobile/.env.example`)
- Login limits, the client-address header and temporary-password lifetime are the `LoginSecurity` section of `apps/api/BHMHockey.Api/appsettings.json` (override with `LoginSecurity__<Name>`); keys and defaults are listed in `apps/api/CLAUDE.md`
- **The DigitalOcean console is what production actually runs with.** `.do/app.yaml` is not applied on deploy, so check the console (or the startup log) before trusting the yaml
- `Jwt__ExpiryMinutes` - login token lifetime, 525600 (1 year) by default from `appsettings.json`; production does not override it. A value that is not a whole number of minutes from 1 to 5256000 stops the API at startup. The API logs the lifetime in effect at startup
- `Jwt__Issuer` / `Jwt__Audience` - production uses `bhmhockey-api` / `bhmhockey-app` (console). Changing either, or `Jwt__Secret`, signs every user out at once
- Never commit secrets

### Sessions and 401s
- The mobile app treats ANY 401 as "session dead": it deletes the saved login and shows the login screen. No installed version can refresh a token
- So the API returns 401 only for a bad, expired or ended token - never for a wrong password on an authenticated endpoint, a permission failure, or its own errors (a failed account lookup is a 503)
- Sessions are ended server-side: a password change or reset and account deletion sign the account out everywhere; logout ends just that device's token. Details: `apps/api/CLAUDE.md` → "Sessions"

### Type Consistency
- Backend DTOs in C# must match TypeScript types in `@bhmhockey/shared`
- When adding fields to entities, update: backend DTO, shared types, any mappers

## App-Specific Docs

- **API patterns, gotchas, commands**: `apps/api/CLAUDE.md`
- **Mobile patterns, gotchas, components**: `apps/mobile/CLAUDE.md`

## OTA Updates

Publish OTA updates from GitHub Actions. Run **Mobile OTA** from the Actions
tab on `main`, or:

```bash
gh workflow run mobile-ota.yml -f message="Description"   # -f platform=ios for one platform
```

The workflow runs the mobile type-check and tests, then
`apps/mobile/scripts/check-native-modules.js`, then
`eas update --branch production`. Its run summary links the update on expo.dev.
Don't publish from a laptop. There, `eas update` inlines `EXPO_PUBLIC_API_URL`
from your local `apps/mobile/.env` into the bundle.

`runtimeVersion` is the fixed string "1.0.0", so an OTA reaches every installed
build. A bundle built against a native module that a user's binary lacks, or a
different version of one, crashes that binary on launch. This is why
`expo-calendar` was replaced with a Google Calendar web link. The check
compares every installed native package and its version with
`apps/mobile/native-modules.baseline.json`, which records the current store
build (1.0.5). If a package is new or at another version, the workflow stops
before publishing, and CI shows a warning on the pull request that caused it.
Ship a store build first.

Once users have moved to a new store build, record it and commit the
baseline. Older binaries still receive every OTA until then:

```bash
node apps/mobile/scripts/check-native-modules.js --write --store-build 1.0.6
```

One-time setup: create an access token in the expo.dev account settings of
`a3quum` (the app.json `owner`) and store it in the `production` environment,
which only `main` can deploy to: `gh secret set EXPO_TOKEN --env production`.
Full steps: `docs/RELEASE_CHECKLIST.md`.

OTA updates JS/styles/assets. Native changes need new build.

## Native Builds

```bash
cd apps/mobile
npx eas-cli build --platform ios --profile production
npx eas-cli submit --platform ios
```

## Development Workflow

1. Backend first - model, migration, service, controller
2. Test via Swagger
3. Frontend - Zustand store action, then UI
4. Test on physical device for networking issues

## Badge Assets

### Adding a New Badge (Full Workflow)

#### Step 1: Create Source Image
- Create badge at **512x512 or 1024x1024** in your design tool
- Export as PNG with **transparent background**
- Save source to `apps/mobile/assets/badges/` (e.g., `my_badge_source.png`)

#### Step 2: Resize for App
```bash
convert apps/mobile/assets/badges/my_badge_source.png \
    -resize 288x288 \
    -gravity center \
    -background none \
    -extent 288x288 \
    apps/mobile/assets/badges/my_badge.png
```

#### Step 3: Register in Code
Add to icon map in `apps/mobile/components/badges/BadgeIcon.tsx`:
```typescript
const iconMap: Record<string, ReturnType<typeof require>> = {
  founding_member: require('../../assets/badges/founding_member.png'),
  my_badge: require('../../assets/badges/my_badge.png'),  // Add here
};
```

#### Step 4: Create the Type and Award It (API)

Both are org-admin endpoints - no SQL, in any environment. `{orgId}` is any
organization the caller administers; badge types are global, so which one you
pass only establishes that you're an admin.

```bash
# Create the type. iconName MUST match an iconMap key (Step 3), and the bundle
# carrying the artwork must already be on devices - otherwise every holder
# sees a blank space where the badge should be.
curl -X POST "$API/organizations/$ORG_ID/badge-types" \
  -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' \
  -d '{"code":"MY_BADGE","name":"My Badge Name",
       "description":"Shown in the trophy case","iconName":"my_badge",
       "category":"special","sortPriority":10}'

# Award it. Any non-ghost account is eligible (a deleted account too: it keeps
# its history), up to 200 per call.
# occasion is the line shown under the badge in the celebration and detail views.
curl -X POST "$API/organizations/$ORG_ID/badges/award" \
  -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' \
  -d '{"badgeCode":"MY_BADGE","userIds":["<guid>","<guid>"],
       "occasion":"AMP Ironman Game - July 25, 2026"}'
```

Awarding is idempotent and partial by design: the response reports each id as
`awarded`, `already_held` or `unknown_user` (guests read
as unknown) instead of failing the whole batch over one bad id. New awards land
with `CelebratedAt = NULL`, which is what triggers the celebration modal.

Mistakes come off with `DELETE /organizations/{orgId}/badges/{userBadgeId}`.

#### Step 5: Clear Cache & Test
```bash
cd apps/mobile && npx expo start --clear
```

### Why 288x288?
| Location | Display Size | On @3x Device |
|----------|--------------|---------------|
| Celebration Modal | 96px | 288px needed |
| Trophy Case | 48px | 144px needed, crisp |
| Badge Row (roster) | 24px | Downscaled, crisp |

288px ensures crisp display at the largest size (96px celebration modal on @3x retina screens).
