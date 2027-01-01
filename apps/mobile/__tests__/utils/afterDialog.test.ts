jest.mock('react-native', () => ({
  InteractionManager: { runAfterInteractions: jest.fn((task: () => void) => task()) },
}));

import { InteractionManager } from 'react-native';
import { afterDialogCloses, DIALOG_CLOSE_MS } from '../../utils/afterDialog';

describe('afterDialogCloses', () => {
  beforeEach(() => {
    jest.useFakeTimers();
    (InteractionManager.runAfterInteractions as jest.Mock).mockClear();
  });
  afterEach(() => jest.useRealTimers());

  it('does not run the action while the alert is still closing', () => {
    const action = jest.fn();
    afterDialogCloses(action);
    jest.advanceTimersByTime(DIALOG_CLOSE_MS - 1);
    expect(action).not.toHaveBeenCalled();
  });

  it('runs the action once, after the alert has closed and interactions have settled', () => {
    const action = jest.fn();
    afterDialogCloses(action);
    jest.advanceTimersByTime(DIALOG_CLOSE_MS);
    expect(InteractionManager.runAfterInteractions).toHaveBeenCalledTimes(1);
    expect(action).toHaveBeenCalledTimes(1);
    jest.advanceTimersByTime(DIALOG_CLOSE_MS * 10);
    expect(action).toHaveBeenCalledTimes(1);
  });
});
