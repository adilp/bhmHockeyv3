import { create } from 'zustand';
import { userService } from '@bhmhockey/api-client';
import type { GameReminderSettingsDto, UpdateGameReminderRequest } from '@bhmhockey/shared';
import { getErrorMessage } from '../utils/errors';

/**
 * The signed-in person's game reminder (Profile tab). `settings` stays null until
 * the server answers: a server without the feature shows nothing.
 */
interface GameReminderState {
  settings: GameReminderSettingsDto | null;
  error: string | null;
  fetch: () => Promise<void>;
  /** Shows the change at once and puts it back if the server refuses. */
  save: (change: UpdateGameReminderRequest) => Promise<boolean>;
}

export const useGameReminderStore = create<GameReminderState>((set, get) => ({
  settings: null,
  error: null,

  fetch: async () => {
    try {
      set({ settings: await userService.getGameReminder(), error: null });
    } catch {
      // older server, or no connection: the section stays hidden
    }
  },

  save: async (change) => {
    const before = get().settings;
    if (before) set({ settings: { ...before, ...change } as GameReminderSettingsDto });
    try {
      set({ settings: await userService.updateGameReminder(change), error: null });
      return true;
    } catch (error) {
      set({ settings: before, error: getErrorMessage(error, 'Your game reminder could not be saved. Please try again.') });
      return false;
    }
  },
}));
