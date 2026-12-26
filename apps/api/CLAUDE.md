# BHM Hockey API

## Quick Start

```bash
yarn api                              # From monorepo root - starts on port 5001
curl http://localhost:5001/health     # Health check
open http://localhost:5001/swagger    # API docs
```

## Tech Stack

- .NET 8 Web API with Entity Framework Core
- PostgreSQL (port 5433 local, DigitalOcean in prod)
- JWT authentication with BCrypt password hashing
- Expo Push API for notifications

## Project Layout

- `Controllers/` - HTTP endpoints (Auth, Users, Organizations, Events, Notifications)
- `Security/` - Login throttling, client address, password rules, temporary passwords
- `Services/` - Business logic, one interface + implementation per domain
- `Services/Background/` - Background jobs (waitlist, notification cleanup)
- `Models/Entities/` - Database models (User, Organization, Event, etc.)
- `Models/DTOs/` - Request/response objects grouped by domain
- `Data/AppDbContext.cs` - EF Core context with all configurations
- `Program.cs` - Startup, DI registration, middleware

## Commands

```bash
dotnet test                                    # Run 213+ unit tests
dotnet ef migrations add MigrationName         # Create new migration
dotnet run --project BHMHockey.Api             # Run API directly
```

## Critical Patterns

### Authorization
- Always use `OrganizationAdminService.IsUserAdminAsync()` for admin checks
- Never check `Organization.CreatorId` directly - use the admin service
- Event management: creator owns standalone events, org admins own org events
- Creating an event under an organization requires being an admin of that (active) organization - otherwise 403. `Visibility` must be one of the three valid values on create, and on update when it changes - otherwise 400

### Who Sees Contact Details
- `GET /events/{id}/registrations` returns the same keys to everyone, but only a caller who can manage the event (`CanUserManageEventAsync`) gets other people's email, phone, Venmo handle, role, payment fields and waiver flag. For anyone else those are blank (`""` / `null` / `false`) on every row but their own. Never drop the keys - installed apps and the AMP Vision script read this response
- Tournament emails: the admins list and team member lists fill `userEmail` per viewer (own row in full; tournament admins get a masked form, or the full address of a team member who accepted; everyone else `""`). Team player search matches names by substring and email only as a complete address, and returns emails masked (`EmailMasker.MaskEmail`)
- "Spots Available" reminders (`NotFullGameReminderService`) go only to subscribers of the game's organization with notifications on. A game with no organization sends none

### Role-Based Access Control
- Controllers read the role from the principal: `User.FindFirst(ClaimTypes.Role)` / `GetCurrentUserRole()`
- That claim is NOT the one in the token. On every request the JWT `OnTokenValidated` handler replaces it with the account's current `Role` from the database, so a role change applies to existing tokens on the next request - nobody has to log in again
- Never authorize from the role inside a token, and keep reading roles through the principal so this keeps working
- Valid roles: `"Player"`, `"Organizer"`, `"Admin"`
- Only Organizer/Admin can create events and organizations (an event under an organization also needs org-admin rights - see Authorization)
- Only Admin can access admin panel endpoints (`/auth/admin/*`), except `test-email`, `client-address` and `confirm-email`, which organization admins can use too

### Sessions (login tokens can be ended)
Installed apps cannot be force-updated, cannot refresh a token, and answer ANY 401 by deleting their saved login. That shapes everything here:

- **Every authenticated request is checked against the account** (`SessionTokenValidation.OnTokenValidated` → `IAccountSessionService`): the user must exist and be active, the token's `token_version` claim must equal `User.TokenVersion`, and the token's `jti` must not be in `RevokedTokens`. Otherwise 401.
- **A token with no `token_version` claim counts as version 0.** That is what keeps tokens issued before this existed working. Do not "tidy" it into a rejection.
- **Sign an account out everywhere** by incrementing `User.TokenVersion` (password change, password reset, admin reset, account deletion). **Sign out one device** by adding its `jti` to `RevokedTokens` (`POST /api/auth/logout`, which also stops notifications to that device - see "Devices and push tokens").
- **Cache:** account state is cached per user for 30 seconds (`AccountSessionCache.Lifetime`; single instance, `IMemoryCache`). Anything that changes `IsActive`, `Role`, `TokenVersion` or a user's revoked tokens MUST call `IAccountSessionService.Evict(userId)` after `SaveChangesAsync`, or the change waits out the cache. A change made straight in the database takes up to 30 seconds.
- **Never answer 401 for the server's own trouble.** If the account lookup fails the request ends as 503 (`UseSessionCheckFailureAs503`), never 401. A rejection is also never issued from a cached copy alone - it is re-read from the database first.
- **Never return 401 from a controller for anything but a bad or missing token.** A wrong current password, a permission failure, a business rule: use 400 / 403 / 404. A 401 logs the user out on their phone.
- `POST /auth/change-password` returns a fresh `token` next to `message` so the device that made the change stays signed in; its declared return type stays `ActionResult` because the installed-client contract test pins it.

### UserDto Updates
When adding fields to `User` entity, update ALL `UserDto` creation sites:
- `AuthService.MapToUserDto()`
- `EventService.MapToDto()` (multiple locations)
- `NotificationPersistenceService`

### Devices and push tokens (`Services/DevicePushTokens.cs`)
- An account can be signed in on several devices. Each has a row in `DevicePushTokens` (token unique, plus `SessionId` = the `jti` of the login token the device used when it saved its push token). Logging out presents the same login token, which is how the server removes only that device - no app change needed, so installed apps get it too.
- `User.PushToken` is kept: it always holds one of the account's device tokens, or null when it has none. Callers keep asking "does this user have a token?" and passing it on; `NotificationService.SendBatchPushNotificationsAsync` adds every other device of the account that owns each token, and sends in requests of at most 100 (Expo's limit).
- Change devices only through `DevicePushTokens` (`SaveAsync`, `RemoveForSessionAsync`, `RemoveAllAsync`), never by writing `User.PushToken` directly, or the two drift apart. Anything that ends every login (password change/reset, account deletion) calls `RemoveAllAsync`.

### Deleted accounts (`UserService.DeleteAccountAsync`, `AuthService.RegisterAsync`)
- Deleting is a deactivation (`IsActive = false`). Kept: name, email, organization memberships, registrations for games already played, stats, badges. Removed: phone, Venmo handle, devices, admin roles, auto-roster entries, current league-season team spots and captaincies, sign-ups for games not yet played; `Role` goes back to `Player`. An organization's only admin is refused until someone else is an admin.
- **Memberships are kept and filtered**: member lists, member counts, admin lists and organization announcements skip users with `IsActive == false`. A new list or count over `OrganizationSubscriptions` / `OrganizationAdmins` must do the same.
- **History still links to them**: results, past-game import and badge awards treat a deleted account like any other (only guests and unknown ids are skipped). Leaderboards and stat pages do not show them.
- Signing up with a deleted account's email does NOT hand the account over: sign-up answers 400 (`code: "account_restore_email_sent"`) and emails that address a link and code (`PasswordResetService.RequestAccountRestoreAsync`, a reset row with `RestoresAccount = true`). Completing that reset with a new password reactivates the account (same id, old name and history). An ordinary "forgot password" never restores a deleted account: it is treated as an address with no account and gets the same "no account" note (see "Password reset by email"), which points at Sign Up. The one exception: while a restore email sent by sign-up is still usable, a reset request for that address sends the restore email again (that is what "Send a new email" on the app's code screen does). Only with `EmailVerification:Required=false` does sign-up reactivate on the spot. Emails are matched without regard to capitals or surrounding spaces at sign-up, login and reset.

### Password reset by email (`Services/PasswordResetService.cs`, `Security/NoAccountNoticeLimiter.cs`)
- `POST /api/auth/password-reset/request` answers with the same status and body for every address (`PasswordResetController.RequestAcknowledgement`, which installed apps display as-is). Never let the response depend on whether an account exists, on a limit, or on a failed send.
- An address with an active, non-guest account gets a link and a 6-digit code (3 emails per 15 minutes per account). An address with **no** account - or a deleted one - gets a short note saying so, with no link and no code, so nobody waits for an email that is not coming. Only the owner of the mailbox learns anything.
- That note lets anyone make the server email any address, so it is rationed in memory (per process, like `LoginThrottle`; nothing about a non-user is stored): one per address per 24 hours, 5 an hour across all addresses, keyed on a hash of the trimmed, lower-cased address. A held-back note changes nothing in the response. Never sent to a guest player's address, anything at `placeholder.bhmhockey`, or something `SignUpValidator.IsValidEmail` rejects.
- Settings (`PasswordReset` section): `NoAccountNoticeHoursPerAddress` (24; below 1 means 24) and `MaxNoAccountNoticesPerHour` (5; **zero switches the note off** - it does not mean unlimited), beside `LinkBaseUrl` and `ExpiryMinutes` (30).
- No address is logged on this path, and a failed send logs only the exception type: a mail server's error text can quote the address.
- Tests: `Pipeline/NoAccountNoticePipelineTests.cs` (through the real app), `Security/NoAccountNoticeLimiterTests.cs`; service tests pass `TestSecurity.NewNoticeLimiter()`.

### Email confirmation (`Security/EmailVerificationGate.cs`, `Services/EmailVerificationService.cs`)
- A new account starts with `User.EmailVerifiedAt = null` and sign-up emails it a 6-digit code and a link. Accounts that existed before this were marked confirmed by the migration, so nobody already using the app is affected.
- **Until confirmed, an account may look but not act.** `UseEmailVerificationGate` (after authentication) lets through every GET, everything under `/api/auth`, `/api/notifications`, `PUT`/`DELETE /api/users/me` and the push-token save; any other write is **403** `{ message, code: "email_not_verified" }`. Never 401. Reads stay open deliberately: a freshly installed app may be running a bundle older than the Confirm Email screen, and must still work until the person opens the email. A new endpoint an unconfirmed account must be able to call has to be added to `IsAllowedBeforeVerification`.
- The gate reads an `email_verified` claim that `SessionTokenValidation` adds from the cached account state, so anything that sets `EmailVerifiedAt` must call `IAccountSessionService.Evict(userId)`.
- Confirming: `POST /api/auth/email-verification/confirm` (code, signed in), or the emailed link - `GET .../confirm?token=` only shows a page with a button, and `POST .../confirm-link` (the button) confirms. Opening the link must never confirm by itself: mail scanners follow links. Completing an email password reset also confirms the address.
- `emailVerified` is sent on the sign-up and login responses' user and `GET /users/me`, via `AccountUserDto` (same rule as `mustChangePassword`: never on `UserDto`).
- **Confirming by hand:** `POST /api/auth/admin/confirm-email` with `{ "email": "..." }` marks one account confirmed, for a person whose mail provider never delivers the email. Open to app admins and organization admins (like the email test). The account is named by its exact address - there is no search - and the reply says how many confirmation emails the server tried to send it and when (`confirmationEmailsAttempted`, `lastConfirmationEmailAt`), which is the quickest way to tell "never sent" from "sent but not delivered". 404 when no account uses the address (usually a typo at sign-up), 400 for a deleted account or the caller's own. Each use is logged with the admin's id.
- Codes and link tokens are stored only as hashes (`Security/OneTimeCodes.cs`); a code allows 5 guesses, claimed atomically; a newer email invalidates older ones; 3 emails per 15 minutes per account.
- Settings (`EmailVerification` section): `Required` (default `true`; `EmailVerification__Required=false` switches the gate and the emails off and lets sign-up reactivate deleted accounts directly - the escape hatch when email delivery is down, since otherwise no new account can get going), `ExpiryMinutes` (1440), `LinkBaseUrl` (this API's own `/api/auth/email-verification/confirm`).
- Tests: service tests pass `TestSecurity.VerificationOff()`; the rules themselves are tested through the real pipeline in `Pipeline/EmailConfirmationPipelineTests.cs` (`SessionApiFactory.RequireEmailConfirmation`).

### Organization types and leagues (`Services/LeagueService.cs`, `Controllers/LeaguesController.cs`)
- `Organization.Type` is `Pickup` (every organization from before leagues; the database default), `Skills` (a label only: behaves exactly as Pickup) or `League`. Read and changed through `GET`/`PUT /api/organizations/{id}/settings` with the league settings: `SeasonLengthGames`, `RollOverTeams` / `RollOverRosters` / `RollOverCaptains` (all on by default) and `EnableRosterPositions` (any type).
- **None of it is on `OrganizationDto` or any other response the installed app reads**, and organization create/update do not take it: the installed-client contract test forbids changing those shapes. League data is served only by the new routes (`additive_endpoints.txt`). Keep it that way.
- A league has seasons (`LeagueSeasons`): a number of games, not consecutive weeks (a season may break). At most one is `Current` (a filtered unique index); the rest are `Archived` and read-only. Adding a season while one is current needs `endCurrentSeason: true`; it archives the current one and rolls over from it what the switches say (teams with name and color; their rosters; captain and alternate, who are added to the team if rosters are off). Deactivated accounts and guests do not roll over; everyone starts the season unpaid.
- Teams (`LeagueTeams`) have a name unique in the season, a `#RRGGBB` color, a captain and an alternate captain, both members of the team and never the same person. A player is on one team per season (unique `SeasonId, UserId` on `LeagueTeamMembers`), and must be a member (subscriber or admin) of the organization.
- Who: the commissioner is any organization admin (`IsUserAdminAsync`) and does everything; the captain or the alternate may set or clear the alternate (the alternate can do everything the captain can); organization members may read. Season payment (`SeasonPaidAt`) is marked by the commissioner and shown only to the commissioner and the player (`seasonPaid` null for others).
- **A season ends only with no games left**: archiving it, or starting the next season (`endCurrentSeason`), is refused (`LeagueService.GamesLeftMessage`) while any of its games is neither cancelled nor over (`EventService.HasEnded`). The commissioner cancels each remaining game one at a time on the schedule; there is deliberately no bulk cancel, so no game is cancelled by mistake.
- **Past seasons** (`Services/LeagueAccess.cs`): an archived season, its teams and its schedule are open only to the commissioner, the captains and alternates of the current season, and whoever was captain or alternate in that season. `GET /organizations/{id}/seasons` leaves the others' past seasons out; `GET /seasons/{id}` and `GET /seasons/{id}/games` answer 403 (`LeagueAccess.PastSeasonMessage`). A game's own lineup (`/league-games/{id}/lineup`) stays open to members.
- Account deletion takes the player off their team in a current season and out of its captaincy; archived seasons keep them.
- Organizations inserted by an older build get the new columns' database defaults. The model pairs each `HasDefaultValue` with `ValueGeneratedNever()` so this build always writes its own value: without it EF would treat an explicit `false` as "unset" and the database would store `true`.
- **Schedule** (`Services/LeagueScheduleService.cs`): the commissioner posts games to the current season - many at once (`POST /seasons/{id}/games` with a list; members get ONE "schedule posted" notice) or one later (one "New Game" notice) - and moves (`PUT /league-games/{id}`) or cancels them (`POST /league-games/{id}/cancel`, both teams told). Date and time are entered in Central (`America/Chicago`). The read lists each day's bye teams.
- **A league game is an ordinary `Event`** with `LeagueSeasonId`, `LeagueTeam1Id`, `LeagueTeam2Id` (not on `EventDto`). It is created free (Cost 0), published, roster already published and members-only, which keeps payment, payment-reminder, publish-reminder and auto-publish jobs off it; the "spots available" job skips it by `LeagueSeasonId`. Lineups will map Team1 to `Black` and Team2 to `White`, so an older app still shows two sides.
- **Nobody signs up for a league game**, in any app version: `RegisterAsync` (which also covers joining a waitlist) answers `EventService.LeagueGameSignUpMessage`, and the organizer's pickup roster tools (add player, guest, move to roster/waitlist, team swap, roster order) answer `LeagueGameOrganizerMessage`. A new path that adds someone to a game must refuse league games the same way.
- **Lineups** (`Services/LeagueLineupService.cs`): a team's captain or alternate (or the commissioner) sets the team's own players for a game, in order (`PUT /league-games/{id}/lineup/{teamId}`; subs already in stay). A lineup entry is an ordinary `EventRegistration` (Registered, no payment, Team1 as `Black`, Team2 as `White`), so the game's roster, the hour-before reminder and older apps see it. The reminder names the league team ("You're playing for ..."), never "Team Black".
- **Subs**: a goalie sub can be any user with goalie in their profile and goes straight in; a skater sub must be on a team with no game that Central day (the bye) and waits as a `LeagueSubRequests` row until the OTHER team's captain or alternate (or the commissioner) approves it. The other captains are pushed the request; the sub is pushed once approved. One pending request per player per game (filtered unique index).
- **For the app's lists**: `GET /league-games/mine` returns every league game in the caller's leagues with its two teams and the caller's own team in it (lineup or sub). It is how the app tells league games from pickup games, since `EventDto` carries no league fields. `GET /league-games/{id}/goalies?query=` lets the game's captains (or the commissioner) find any goalie by name for a sub: names only, never an email, less anyone on the two playing teams or already in the game.
- League notices carry a game's id (`league_schedule`, `league_game_cancelled`, `league_sub_requested`, `league_sub_approved`): an older app opens the game for any notice type it does not know.
- Migrations `AddLeagues`, `AddLeagueGames`, `AddLeagueSubRequests` (SQL in `docs/leagues/`). Tests: `Services/LeagueServiceTests.cs`, `Services/LeagueScheduleServiceTests.cs`, `Services/LeagueLineupServiceTests.cs`, `Controllers/LeaguesControllerTests.cs`.

### Personal game reminder (`Services/GameReminderService.cs`)
- A person may ask for one push a day at a time they choose (Central), listing the games they are on the roster for - the next day's (`DayBefore`, the default) or the same day's. Any game, any organization type; registered only (not waitlisted), the game `Published` or `Full` and not yet started. Nothing is sent on a day with no games. Off until turned on.
- `GET`/`PUT /api/users/me/game-reminder` (`{ enabled, dayBefore, time: "HH:mm" }`; a field left out is kept). Stored in its own table, `UserGameReminders` (one row per user), never on `User`/`UserDto`.
- `GameReminderBackgroundService` runs every 5 minutes. `LastSentOn` (a Central date) makes it once a day; it is set even when there was nothing to send. Turning it on (or moving the time) after today's time has passed starts the next day, so flipping the switch never sends a push on the spot.
- Notice type `game_day_reminder`, with the first game's id (older apps open that game). The hour-before reminder (`EventReminderService`) is separate and unchanged.
- Migration `AddGameReminders` (SQL in `docs/game-reminders/`). Tests: `Services/GameReminderServiceTests.cs`.

### Roster changes take turns (`Services/EventRosterLock.cs`)
- Anything that counts a game's roster and then writes to it (sign-up, cancel, organizer removal, payment verification, move to roster, add player) first takes `EventRosterLock.AcquireAsync(_context, eventId)`: a transaction holding a row lock on the game. Load the game and count AFTER acquiring it, commit before sending notifications. New paths that fill or free a spot must do the same.
- Automatic promotion (`WaitlistService.PromoteFromWaitlistAsync`) only promotes players whose payment is Verified, in the organizer's waitlist order, into the position that opened (`freedPosition`). Raising `MaxPlayers` promotes nobody, by design.
- Notices meant for "the organizer" go to everyone who runs the game: `EventManagers.GetAsync` (every active admin of the organization, or the creator of a standalone game).

### Database
- Migrations auto-apply on startup (Program.cs)
- Always additive migrations - never drop columns
- JSON columns use JSONB in PostgreSQL, custom converters in tests
- All dates stored as UTC, converted to Central Time for display
- **EF Core uses PascalCase** for table/column names (e.g., `"UserBadges"`, `"FirstName"`) - use quotes in raw SQL

### Background Services
- Singletons that create scopes per execution
- Don't inject scoped services directly - create scope first
- WaitlistBackgroundService runs every 15 minutes
- NotificationCleanupBackgroundService runs daily (30-day retention)

## Validation Rules

| Field | Valid Values |
|-------|-------------|
| User Roles | `"Player"`, `"Organizer"`, `"Admin"` |
| Skill Levels | `"Gold"`, `"Silver"`, `"Bronze"`, `"D-League"` |
| Event Visibility | `"Public"`, `"OrganizationMembers"`, `"InviteOnly"` |
| Event Status | `"Draft"`, `"Published"`, `"Full"`, `"Completed"`, `"Cancelled"` |
| Payment Status | `null`, `"Pending"`, `"MarkedPaid"`, `"Verified"` |
| Position Keys | `"goalie"`, `"skater"` |
| Venmo Handle | A Venmo username: 5-30 letters, digits, `-` or `_`. Stored bare (no `@`) |

### Request sizes and ranges (`Services/RequestLimits.cs`)
- Every limit on what a request may store lives in `RequestLimits` and is called explicitly from the service - not through `[ApiController]` model validation, whose automatic 400 is not the `{ "message" }` shape the apps read.
- A refusal is an `InvalidOperationException` whose message names the field (400 `{ "message" }`).
- **On an edit, check a field only when the value sent differs from the stored one.** The apps' edit forms send every field back, so a record that predates a rule must stay editable. Follow this when adding a rule.
- Null means "not sent" and is never refused. Paging values (`GET /notifications`) are clamped, never refused.
- Bounds are deliberately far outside what the app's forms produce (names 100, event name 200, free text 5,000, waiver 50,000, 1-500 players, 1-1440 minutes, cost 0-10,000, dates from 2000 to ten years ahead). Do not tighten them toward the forms' own limits - old app versions cannot be updated.

### Venmo handles (`Services/VenmoHandleValidator.cs`)
- Normalized on sign-up and on a profile save that changes the handle: spaces, a leading `@` and a pasted `venmo.com/...` link reduce to the bare username; anything else is refused. A handle sent back unchanged is stored as is.

### Player sign-up (`EventService.RegisterAsync`)
- A player can only register for a game `GetByIdAsync` would show them; an invisible game answers `"Event not found"`, exactly like a missing one. Cancelled games and deactivated accounts are refused. Organizer paths (add player, auto-roster, move to roster, guests) are exempt.

### Player search for the add-player screen (`EventService.SearchUsersForEventAsync`)
- Names match by substring; an email matches only as a complete address. Emails are returned masked (`EmailMasker`, e.g. `j•••@gmail.com`) - never return a full address from a search.

## Error Handling

- Services throw `InvalidOperationException` for business rule violations
- Services throw `UnauthorizedAccessException` for auth failures
- Controllers catch and map to `BadRequest`/`Unauthorized`
- Services throw `TooManyAttemptsException` when an attempt is refused for now; a global filter answers 429 (see Login and Password Security)
- Return `null` from services to hide resource existence (404 vs 403)

### Login and Password Security (`Security/`)

Everything here lives in `Security/`; controllers and services only call into it.

- **Status codes are a contract with installed apps.** Every app version treats ANY 401 as a dead session and deletes the saved login. "Slow down" is always **429** with `Retry-After` and `{ message }` (`TooManyAttempts`); a rejected password or sign-up field is **400** with `{ message }`. Apart from a bad or ended token (see Sessions), the only 401s are login's own "Invalid email or password" / expired temporary password.
- **Throttling** (`LoginThrottle`, in memory, per process): `[ThrottleLogin]` on the login action counts each attempt before the password is checked and forgets the count on success. 5 failures for one email from one address -> 1 minute wait, doubling to a 15 minute cap; 20 failures for one email across all addresses -> 1 minute wait per further attempt. Unknown emails are counted the same way. Wrong "current password" on change-password is counted per account; services signal it with `TooManyAttemptsException` (NOT an `InvalidOperationException`, so controller catch blocks do not turn it into a 400/401 - never add a catch-all around it).
- **Per-address limit**: `[EnableRateLimiting(LoginSecurityExtensions.AuthEndpointsPolicy)]` on register, login, forgot-password and the password-reset controller (60 requests/minute). Nothing else is rate limited.
- **Client address** (`IClientAddressResolver`): read from the `do-connecting-ip` header that DigitalOcean App Platform sets, counting from the end of the header's values. Never use `X-Forwarded-For` or `Connection.RemoteIpAddress` for limits - behind the proxy they are the proxy. `null` means "skip the per-address limit", never "one shared bucket".
- **Password rules** (`PasswordPolicy`): applied to NEW passwords only (sign-up, change, reset) - 8+ characters, at most 72 bytes, not common, not built from the user's name/email/app name. Never apply it at login: existing shorter passwords must keep working.
- **Sign-up** goes through `SignUpValidator` (trims the email, checks its format, requires names).
- **Checking a password**: always `PasswordVerifier.Matches(password, user)`. It does the same bcrypt work for an unknown email, a ghost player or an empty hash, so login does not reveal which emails have accounts.
- **Temporary passwords** (`TemporaryPassword`): admin reset issues `xxxx-xxxx-xxxx` from a cryptographic generator, sets `User.MustChangePassword` and `User.TemporaryPasswordExpiresAt` (72 h). Login refuses it after expiry. Any path that sets a user-chosen password must call `TemporaryPassword.Clear(user)`.
- **`mustChangePassword`** is sent only on the login response's user and `GET /users/me`, via `AccountUserDto` (derives from `UserDto`). Do not add it to `UserDto` itself - that would publish it in rosters and change every response that embeds a user.
- Tests: construct services with `TestSecurity.NewThrottle()` (a loose `Mock<ILoginThrottle>` refuses every attempt) and a `FakeClock`; test passwords must satisfy the policy (`TestSecurity.GoodPassword`).

Settings (`LoginSecurity` section of `appsettings.json`; override with `LoginSecurity__<Name>`; zero disables that limit):

| Key | Default | Meaning |
|-----|---------|---------|
| `ClientAddressHeader` | `do-connecting-ip` | Header the proxy puts the caller's address in. Empty = use the connection's address |
| `ClientAddressProxyHops` | `1` | Which value to read, counted from the end of the header |
| `MaxFailedLoginsPerAddress` | `5` | Failures for one email from one address before a wait |
| `MaxFailedLoginsPerAccount` | `20` | Failures for one email across all addresses before a wait |
| `LockoutSeconds` / `MaxLockoutSeconds` | `60` / `900` | First wait, and the cap it doubles up to |
| `FailureMemoryMinutes` | `60` | Idle time after which a failure count is forgotten |
| `MaxTrackedEntries` | `20000` | Memory bound for failure counts |
| `MaxWrongCurrentPasswords` | `5` | Wrong current passwords on change-password before a wait |
| `AuthRequestsPerAddress` / `AuthRequestWindowSeconds` | `60` / `60` | Per-address limit on the auth endpoints |
| `TemporaryPasswordHours` | `72` | Lifetime of an admin-issued temporary password |

### Logging
- Inject `ILogger<T>` into controllers and services via constructor
- Log at `Warning` level when returning error responses (NotFound, BadRequest, Conflict)
- Include structured parameters: `_logger.LogWarning("Action failed for {EventId}: {Message}", eventId, result.Message)`
- Reference: `NotificationService` and `WaitlistBackgroundService` for existing patterns
- **Do NOT** skip logging on failure paths — silent failures make debugging impossible

## Environment Config

Required in `appsettings.Development.json`:
```json
{
  "ConnectionStrings": {
    "DefaultConnection": "Host=localhost;Port=5433;Database=bhmhockey;..."
  },
  "Jwt": {
    "Secret": "min-32-character-secret-key",
    "Issuer": "BHMHockey",
    "Audience": "BHMHockeyApp"
  }
}
```

Production uses `DATABASE_URL` env var (auto-converted from postgres:// format).

### JWT settings
- `Jwt:ExpiryMinutes` (env `Jwt__ExpiryMinutes`) is the login token lifetime. `appsettings.json` ships 525600 (1 year) and production does not override it. There is no refresh flow, so a short value logs everyone out on a timer.
- It is parsed by `JwtSettings.GetExpiryMinutes`: a value that is not a whole number of minutes from 1 to 5256000 stops the app at startup. The lifetime in effect is logged once at startup.
- Production's `Jwt__Issuer` / `Jwt__Audience` are `bhmhockey-api` / `bhmhockey-app`, set in the DigitalOcean console (they differ from the `appsettings.json` defaults). Changing the issuer, audience or secret invalidates every issued token.
- The console, not `.do/app.yaml`, is what production runs with; keep the yaml matching it.

## Naming Conventions

- Classes/Methods: PascalCase (`UserService`, `GetByIdAsync`)
- Parameters/Variables: camelCase (`userId`, `eventId`)
- Interfaces: `I` prefix (`IAuthService`)
- DTOs: Suffix with `Dto`, `Request`, `Response`

## Common Gotchas

- PostgreSQL runs on port **5433** (not 5432); `yarn dev`/`yarn db` starts it via `docker-compose.yml`
- First startup is slow due to auto-migrations
- Tests use InMemory DB with different JSON handling than PostgreSQL
- JWT tokens last 1 year (`Jwt:ExpiryMinutes`, 525600) - see "JWT settings" and "Sessions" above
- The pipeline tests (`BHMHockey.Api.Tests/Pipeline/`) host the real app with `WebApplicationFactory<Program>`; anything that lives in middleware or the auth handler is tested there, not in service tests
- Push notifications require valid `ExponentPushToken[]` format
- Cannot remove last admin from organization

## Adding Features

### New Entity
1. Create in `Models/Entities/`
2. Add `DbSet` to `AppDbContext`
3. Configure in `OnModelCreating()`
4. Run `dotnet ef migrations add Name`
5. Create DTOs, service + interface, controller
6. Register service in `Program.cs`
7. Write tests

### New Endpoint
1. Add controller method with `ILogger<T>` (if not already injected)
2. Add service logic with `ILogger<T>` (if not already injected)
3. Add auth checks
4. Add `LogWarning` at all error return paths
5. Write tests (pass `Mock.Of<ILogger<T>>()` in test constructors)
6. Test via Swagger
