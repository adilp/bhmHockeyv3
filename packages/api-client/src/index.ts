// Export API client
export { initializeApiClient, apiClient } from './client';

// Export services
export { authService } from './services/auth';
export { userService } from './services/users';
export { organizationService } from './services/organizations';
export { eventService } from './services/events';
export { notificationService } from './services/notifications';
export { tournamentService } from './services/tournaments';
export { adminService } from './services/admin';
export { gameResultService } from './services/gameResults';
export { leagueService } from './services/leagues';

// Export storage
export { authStorage } from './storage/auth';

// Export types
export * from './types';
