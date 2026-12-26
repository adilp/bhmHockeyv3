/**
 * The game reminder setting: hidden until the server answers, shown changed at once,
 * and put back (with the server's reason) when the server refuses.
 */
const mockGet = jest.fn();
const mockUpdate = jest.fn();
jest.mock('@bhmhockey/api-client', () => ({
  userService: { getGameReminder: mockGet, updateGameReminder: mockUpdate },
}));

import { useGameReminderStore } from '../../stores/gameReminderStore';

const off = { enabled: false, dayBefore: true, time: '08:00' };

describe('gameReminderStore', () => {
  beforeEach(() => {
    jest.clearAllMocks();
    useGameReminderStore.setState(useGameReminderStore.getInitialState(), true);
  });

  it('stays hidden (null) when the server has no such setting', async () => {
    mockGet.mockRejectedValue({ message: 'Not found', statusCode: 404 });
    await useGameReminderStore.getState().fetch();
    expect(useGameReminderStore.getState().settings).toBeNull();
  });

  it('shows a change at once and keeps what the server answers', async () => {
    mockGet.mockResolvedValue(off);
    await useGameReminderStore.getState().fetch();
    let resolve!: (v: unknown) => void;
    mockUpdate.mockReturnValue(new Promise((r) => { resolve = r; }));

    const saving = useGameReminderStore.getState().save({ enabled: true });
    expect(useGameReminderStore.getState().settings!.enabled).toBe(true);   // before the server answers
    resolve({ enabled: true, dayBefore: true, time: '08:00' });
    expect(await saving).toBe(true);
    expect(mockUpdate).toHaveBeenCalledWith({ enabled: true });
  });

  it('puts the setting back and keeps the reason when refused', async () => {
    mockGet.mockResolvedValue(off);
    await useGameReminderStore.getState().fetch();
    mockUpdate.mockRejectedValue({ message: 'Time must be HH:mm (24-hour), for example 08:00', statusCode: 400 });

    expect(await useGameReminderStore.getState().save({ time: '8am' })).toBe(false);
    expect(useGameReminderStore.getState().settings).toEqual(off);
    expect(useGameReminderStore.getState().error).toBe('Time must be HH:mm (24-hour), for example 08:00');
  });
});
