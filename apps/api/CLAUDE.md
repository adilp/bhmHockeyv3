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

### Role-Based Access Control
- Roles are read from the JWT claim (`ClaimTypes.Role`) set at login time
- Valid roles: `"Player"`, `"Organizer"`, `"Admin"`
- Only Organizer/Admin can create events and organizations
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
- Return `null` from services to hide resource existence (404 vs 403)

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
