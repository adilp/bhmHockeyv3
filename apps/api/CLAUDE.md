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
- Tournament emails: the admins list and team member lists fill `userEmail` per viewer (own row in full; tournament admins get a masked form, or the full address of a team member who accepted; everyone else `""`). Team player search matches names by substring and email only as a complete address, and returns emails masked (`EmailMask.Mask`)
- "Spots Available" reminders (`NotFullGameReminderService`) go only to subscribers of the game's organization with notifications on. A game with no organization sends none

### Role-Based Access Control
- Roles are read from the JWT claim (`ClaimTypes.Role`) set at login time
- Valid roles: `"Player"`, `"Organizer"`, `"Admin"`
- Only Organizer/Admin can create events and organizations (an event under an organization also needs org-admin rights - see Authorization)
- Only Admin can access admin panel endpoints (`/auth/admin/*`)
- If a role is changed, the user must re-login for it to take effect

### UserDto Updates
When adding fields to `User` entity, update ALL `UserDto` creation sites:
- `AuthService.MapToUserDto()`
- `EventService.MapToDto()` (multiple locations)
- `NotificationPersistenceService`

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

- **Status codes are a contract with installed apps.** Every app version treats ANY 401 as a dead session and deletes the saved login. "Slow down" is always **429** with `Retry-After` and `{ message }` (`TooManyAttempts`); a rejected password or sign-up field is **400** with `{ message }`. The only 401s are login's own "Invalid email or password" / expired temporary password.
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

## Naming Conventions

- Classes/Methods: PascalCase (`UserService`, `GetByIdAsync`)
- Parameters/Variables: camelCase (`userId`, `eventId`)
- Interfaces: `I` prefix (`IAuthService`)
- DTOs: Suffix with `Dto`, `Request`, `Response`

## Common Gotchas

- PostgreSQL runs on port **5433** (not 5432); `yarn dev`/`yarn db` starts it via `docker-compose.yml`
- First startup is slow due to auto-migrations
- Tests use InMemory DB with different JSON handling than PostgreSQL
- JWT tokens expire in 60 minutes (configurable via `Jwt:ExpiryMinutes`)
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
