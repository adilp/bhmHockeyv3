import { InteractionManager } from 'react-native';

/**
 * How long a native alert takes to close (Android's dialog and iOS's alert
 * both animate out in well under this).
 */
export const DIALOG_CLOSE_MS = 350;

/**
 * Runs `action` once the alert whose button was just pressed has finished
 * closing.
 *
 * A button's onPress fires while its alert is still animating out. Leaving the
 * screen (router.back) or opening another alert during that animation can leave
 * the screen underneath undrawn - a blank grey screen until the app is
 * restarted. So an alert button that saves and then navigates, or may show an
 * error alert, starts its work through this.
 */
export function afterDialogCloses(action: () => void): void {
  setTimeout(() => {
    InteractionManager.runAfterInteractions(action);
  }, DIALOG_CLOSE_MS);
}
