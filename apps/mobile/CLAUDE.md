# BHM Hockey Mobile

## Quick Start

```bash
yarn mobile                    # From monorepo root - starts Metro bundler
npx expo start                 # Or directly in apps/mobile
```

## Tech Stack

- React Native with Expo SDK 54
- Expo Router (file-based navigation)
- Zustand for state management
- TypeScript throughout

## Project Layout

- `app/` - Expo Router screens and layouts
- `components/` - Reusable UI components (import from `components/index.ts`)
- `stores/` - Zustand stores (auth, event, organization, notification)
- `theme/` - Design tokens (colors, spacing, radius, typography)
- `config/` - API URL configuration
- `utils/` - Notifications, Venmo deep links, sharing

## Navigation Structure

```
/                    → Auth check, redirects to (tabs) or (auth)
                       (or to /settings/change-password while the account
                       is on an admin-issued temporary password)
/(auth)/login        → Login screen
/(auth)/register     → Register screen
/verify-email        → Confirm Email (a new account is kept here until it confirms)
/(tabs)/home         → Home tab (upcoming events)
/(tabs)/orgs         → Organizations tab
/(tabs)/events       → Events tab
/(tabs)/alerts       → Notifications tab
/(tabs)/profile      → Profile tab
/events/[id]         → Event detail
/events/create       → Create event modal
/organizations/[id]  → Organization detail
/organizations/[id]/league                 → League: current season, teams, commissioner actions
/organizations/[id]/league/season          → Start a season (or edit one: ?seasonId=)
/organizations/[id]/league/team/[teamId]   → A team: players, captain, alternate, season payment
/organizations/[id]/league/schedule        → The season's games, each day's bye
/organizations/[id]/league/schedule-entry  → Post games in a batch (or move one: ?eventId=)
/organizations/[id]/league/past            → Past seasons (listed only to the commissioner and captains)
/organizations/[id]/league/past/[seasonId] → One past season, read-only: teams, rosters, schedule
```

## Critical Patterns

### State Management (Zustand)
```typescript
// ALWAYS use selectors to prevent re-renders
const user = useAuthStore(state => state.user);        // Good
const { user } = useAuthStore();                       // Bad - re-renders on any change

// Stores handle ALL API calls - never call API from components
await eventStore.fetchEvents();  // Store handles loading, errors, alerts
```

### API Error Handling
The Axios interceptor rejects with a plain `ApiError` object (not an `Error` instance).
```typescript
// BAD - ApiError is a plain object, not an Error instance
catch (error) {
  error instanceof Error ? error.message : 'fallback'  // Always hits fallback!
}

// GOOD - use getErrorMessage() from utils/errors.ts
catch (error) {
  getErrorMessage(error, 'Failed to do something')  // The server's message, or the fallback
}
```
- `getErrorMessage(error, 'fallback')` (`utils/errors.ts`, re-exported from `eventStore.ts`) is the one way to turn a failed request into text. It shows the server's message when the server refused the request (4xx) and the fallback for a server fault (5xx), no connection or a timeout - those carry internals or the HTTP library's own wording, which must not reach the screen
- Stores and screens: use it in every catch block. Never show a fixed sentence when the server gave a reason
- Components: after a failed store call that returns `false`/`null`, read `useEventStore.getState().error` (or the matching store) for the real message
- Never read `error.response.data.message` - it does not exist on an `ApiError`, so the user only ever sees the fallback. The server's message is what tells someone why a password was rejected or how long to wait after too many attempts (HTTP 429)

### Passwords
- `utils/passwordReset.ts` holds `MIN_PASSWORD_LENGTH` (8, matching the API) and `PASSWORD_HINT`; use them instead of typing the number into a screen. The API has more rules (common passwords, passwords built from the user's name) and its message must be shown as-is
- Forgot Password (`app/(auth)/reset-password.tsx`): the server answers every address the same way, so the app never knows whether an account exists. An address with no account gets an email saying so, and the code step shows a hint for the person whose email has not come (`getMissingResetEmailHelp` in `utils/passwordReset.ts`): check spam, the address may have no account, with a link to Sign Up. Opened with `sent=1` (a deleted account being brought back from sign-up) an account does exist, so only the spam part is shown
- `User.mustChangePassword` (login response and `GET /users/me`) means the account is on an admin-issued temporary password. `utils/passwordChangeGate.ts` decides the routing; the guard in `app/_layout.tsx` keeps the user on Change Password until the flag clears

### Confirming the email address
- `User.emailVerified === false` (sign-up and login responses, `GET /users/me`) means a new account has not confirmed its email yet. The server then refuses everything but reads and self-service with a 403. `utils/emailVerificationGate.ts` decides the routing; the guard in `app/_layout.tsx` keeps the user on `app/verify-email.tsx` until it clears. Absent or `true` means confirmed - never treat a missing value as unconfirmed
- The screen takes the 6-digit code, can ask for a new email, and re-reads the account when the app returns to the foreground (the emailed link is confirmed in a browser). Use `useAuthStore().confirmEmail / resendVerificationEmail / refreshUser`
- Sign-up with the email of a deleted account is refused with `ApiError.code === ACCOUNT_RESTORE_EMAIL_SENT`: the server has emailed a link and code, and `register.tsx` sends the person to the reset-password screen (`sent=1`) where the code and a new password bring the account back

### Sessions and 401
- Any 401 makes the API client delete the saved login and send the user to the login screen (`onAuthError` in `app/_layout.tsx`). The exception is a 401 for a request that was sent with a token that has since been replaced - that one is ignored (`packages/api-client/src/client.ts`)
- Changing the password signs the account out on every other device. The server returns a fresh token, `authService.changePassword` saves it, and this device stays signed in. Go through `useAuthStore().changePassword`
- Logging out calls `POST /auth/logout`, which ends that token on the server and stops notifications to this device only (the server finds the device by the login token; other devices keep theirs)
- When the session ends for any reason, `stores/clearOnSignOut.ts` resets every data store (subscribed once in `app/_layout.tsx`). A new store that holds user data must be added to its list

### Theme Usage
```typescript
import { colors, spacing, radius } from '../../theme';

// NEVER hardcode colors or spacing
backgroundColor: colors.bg.darkest,    // Not '#0D1117'
padding: spacing.md,                   // Not 16
borderRadius: radius.lg,               // Not 12
```

### Component Imports
```typescript
// Always import from barrel export
import { EventCard, Badge, EmptyState } from '../../components';
```

### Data Fetching
```typescript
// Use useFocusEffect for screen data, with cleanup
useFocusEffect(
  useCallback(() => {
    fetchData();
    return () => clearData();  // Cleanup on blur
  }, [id])
);
```

### Route Parameters
```typescript
const { id } = useLocalSearchParams<{ id: string }>();
router.push(`/events/${eventId}`);
```

### Screen Headers (Navigation)
**NEVER create custom header components.** Always use the native navigation bar configured in `app/_layout.tsx`.

To set a screen's title, add a `Stack.Screen` entry in `app/_layout.tsx`:
```typescript
// In app/_layout.tsx, inside the <Stack> component:
<Stack.Screen name="admin/index" options={{ title: 'Admin Panel' }} />
<Stack.Screen name="events/[id]/index" options={{ title: 'Event' }} />
```

For dynamic titles based on data, use `useLayoutEffect` in the screen:
```typescript
import { useLayoutEffect } from 'react';
import { useNavigation } from 'expo-router';

export default function MyScreen() {
  const navigation = useNavigation();
  const [data, setData] = useState(null);

  useLayoutEffect(() => {
    if (data) {
      navigation.setOptions({ title: data.name });
    }
  }, [navigation, data]);
}
```

**Why:** Custom headers cause double headers, inconsistent styling, and break native gestures (swipe back).

### Leagues (`stores/leagueStore.ts`, `components/league/`, `utils/league.ts`)
- A league game is an ordinary game (`/events/[id]`), but `EventDto` carries nothing about leagues. The app knows one by `useLeagueStore().myGames[eventId]` (from `GET /league-games/mine`, loaded on the Home and Events tabs and on opening a game). Such a game shows a Lineups tab (`LeagueLineupTab`) instead of the pickup roster, no sign-up footer, no Cancel, no pickup Edit, and its card shows the player's team instead of Black/White and no roster count.
- Organization type and league settings come from `GET /organizations/{id}/settings` (`fetchSettings`), never from `Organization`. The roster reads `enableRosterPositions` from there to pre-fill LD, RD, C, LW, RW (`withDefaultPositionLabels`).
- Past seasons: the app shows "Past Seasons" only when `GET /organizations/{id}/seasons` lists an archived one; the server decides who sees them (commissioner and captains), the app never filters by role.
- The Profile tab's Game Reminder (`components/GameReminderSettings.tsx`, `stores/gameReminderStore.ts`) saves as it is changed and stays hidden until the server answers.
- League dates and times are Central wall-clock strings ("2027-02-28", "14:15"): format them with `formatLocalDate` / `formatLocalTime`, never through `new Date()` in the phone's zone.

## Common Gotchas

### API URL (env-driven)
`config/api.ts` reads `EXPO_PUBLIC_API_URL` from `apps/mobile/.env` (gitignored) and defaults to production when unset. For local dev, `cp .env.example .env` and uncomment the line for your platform:
- iOS Simulator: `http://localhost:5001/api`
- Android Emulator: `http://10.0.2.2:5001/api`
- Physical device: `http://{YOUR_IP}:5001/api`

Env vars are inlined at bundle time — restart Metro (`npx expo start --clear`) after changing `.env`. The `EnvBanner` component shows which API a dev build is pointed at.

### TextInput Placeholder Color
Always set on TextInputs or they'll be invisible:
```typescript
placeholderTextColor={colors.text.muted}
```

### Version Numbers - Update TWO Places
1. `app.json` - version, ios.buildNumber, android.versionCode
2. `ios/BHMHockey/Info.plist` - CFBundleShortVersionString, CFBundleVersion

### Optimistic Updates
Event registration/cancellation/payment use optimistic UI with rollback on failure.
`processingEventId` state prevents double-clicks.

### Push Notifications
- Require physical device (simulator won't work)
- Setup lives in `_layout.tsx` (stays mounted entire app)
- User must be authenticated with push token saved

### Loading States
- Show spinner only when `isLoading && items.length === 0`
- Pull-to-refresh should NOT show loading spinner

### Font Scaling (Android Large Text)
Android users can increase system font size or display size, which can break layouts by causing text to overflow or be cut off.

**Global defaults** are set in `_layout.tsx`:
```typescript
Text.defaultProps.allowFontScaling = false;
TextInput.defaultProps.allowFontScaling = false;
```

**However**, these defaults can be unreliable, so we also use a belt-and-suspenders approach:

1. **Explicit `allowFontScaling={false}`** on Text/TextInput in key components:
   - `FormInput` - labels, inputs, hints
   - `FormSection` - titles, hints
   - `PositionSelector` - position labels
   - `TrophyCase` - badge names, dates
   - `DraggableRoster` - player names, skill levels, team headers

2. **Flexible layouts** with `flex: 1` on text labels that share rows with other elements (e.g., Switch + label)

3. **Native pickers** (`@react-native-picker/picker`) can't have font scaling disabled - they use native Android components. Mitigate by giving pickers adequate height (56px on Android vs 50px).

**When adding new components**, always add `allowFontScaling={false}` explicitly to Text/TextInput that could break layouts on large font settings.

## Design System

### Colors (Sleeper-inspired dark theme)
- Backgrounds: `bg.darkest` (screens), `bg.dark` (cards), `bg.elevated` (inputs)
- Text: `text.primary` (white), `text.secondary`, `text.muted`
- Primary: `primary.teal`, `primary.green`, `primary.purple`
- Status: `status.success`, `status.warning`, `status.error`

### Spacing
`xs` (4), `sm` (8), `md` (16), `lg` (24), `xl` (32)

### Radius
`sm` (4), `md` (8), `lg` (12), `xl` (16), `round` (9999)

## Key Components

| Component | Usage |
|-----------|-------|
| `EventCard` | Event list items with variant-based badges |
| `OrgCard` | Organization list items |
| `Badge` | Status indicators (teal, green, purple, warning, error) |
| `SectionHeader` | Section titles with optional count |
| `EmptyState` | Empty list placeholder |
| `FormInput` | Dark-themed text input with label |
| `EventForm` / `OrgForm` | Create/edit forms |

### Badge Component

Always use the shared `Badge` component for status indicators. Never create custom badge styles.

```typescript
import { Badge } from '../../components';

// Variants: default, teal, green, purple, warning, error
<Badge variant="green">Paid</Badge>
<Badge variant="warning">Pending</Badge>
<Badge variant="error">Unpaid</Badge>
```

**Payment Status Badges — Use Shared Helper:**
```typescript
import { getPaymentBadgeInfo } from '../../utils/payment';

const info = getPaymentBadgeInfo(registration.paymentStatus);
<Badge variant={info.variant}>{info.text}</Badge>
```

NEVER duplicate payment status → variant/text mapping inline. Always use `getPaymentBadgeInfo()` from `utils/payment.ts`.

| Status | Variant | Text |
|--------|---------|------|
| `Verified` | `green` | "Paid" |
| `MarkedPaid` | `warning` | "Awaiting" |
| `Pending` | `error` | "Unpaid" |

**Roster Payment Indicators (Organizer Only):**
In the roster view (`DraggableRoster`), organizers see payment status badges instead of achievement badges for unpaid players. Paid players show their normal achievement badges. Controlled by `canManage` prop.

**Other Players' Payment Status Is Organizer-Only Data:**
The roster endpoint sends other players' `paymentStatus` (and email, phone, Venmo handle, waiver flag) only to someone who can manage the event; everyone else gets them blank except on their own row. A missing status must not be drawn as "Unpaid" - in the waitlist, gate the badge with `showsWaitlistPaymentBadge(canManage, status)` from `utils/payment.ts`. To pay the organizer, use `event.creatorVenmoHandle`, never a roster row.

**Other Common Badges:**
| Use Case | Variant | Text |
|----------|---------|------|
| Registered | `green` | "Registered" |
| Waitlist | `warning` | "Waitlist" or "#N Waitlist" (when published) |
| Organizer | `purple` | "Organizer" |
| Invite Only | `warning` | "Invite Only" |

**Draft Mode Note:** Don't show team assignments in badges when `event.isRosterPublished` is false. A player's own waitlist position ("#N Waitlist") is always shown, even pre-publish; the full ordered waitlist shows pre-publish only when the event's `showWaitlistBeforePublish` setting is on and the viewer is registered or waitlisted.

## Testing

```bash
yarn test              # Run Jest tests
```

Mock `@bhmhockey/api-client` before importing stores in tests.

## OTA Updates

The next production release can ship as an OTA. `utils/calendar.ts` ("Add to
Calendar") uses a Google Calendar web link rather than a native module, so the
JS bundle imports only native modules already in the current store build
(1.0.5). An `eas update` at the pinned `runtimeVersion` "1.0.0" reaches older
builds without crashing them.

> Before adding a native module or changing native config, remember
> `runtimeVersion` is a fixed string — an OTA reaches every build that shares
> it, so a JS bundle importing a native module absent from a user's binary
> crashes it on load. Ship those changes as a store build first, then OTA.
> (`expo-calendar` was removed for exactly this reason.)
> Full steps: `docs/RELEASE_CHECKLIST.md`.

```bash
cd apps/mobile
npx eas-cli update --branch production --message "Description"
```

OTA can update JS/styles/assets. Native changes require new build.

## Native Builds

```bash
npx eas-cli build --platform ios --profile production
npx eas-cli submit --platform ios
```
