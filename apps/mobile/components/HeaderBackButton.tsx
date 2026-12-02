import React from 'react';
import { Platform, Pressable, StyleSheet, Text } from 'react-native';
import { Ionicons } from '@expo/vector-icons';
import { useNavigation } from 'expo-router';
import { colors } from '../theme';

/**
 * A header back button drawn in JS, used in place of the system one on iOS 26+.
 *
 * Why: react-native-screens 4.16.0 (the version compiled into the store build)
 * turns the system back button's touch handling off when a pop starts and
 * relies on finding the button again afterwards to turn it back on. On iOS 27
 * that second step misses after popping to a screen with no back button (the
 * tabs), so the button stays dead for the rest of the session: Back works the
 * first time and never again. Swipe-back keeps working, which is why it reads
 * as "the back button doesn't always work".
 *
 * A JS button never goes through that native path, so this fix ships over the
 * air. Once a store build carries react-native-screens >= 4.17 (which removed
 * the faulty code) this file and its uses can be deleted.
 */

interface HeaderBackButtonProps {
  /** Supplied by the navigator: false on the first screen of a stack. */
  canGoBack?: boolean;
  /** Supplied by the navigator: the screen's `headerBackTitle`. */
  label?: string;
}

const MAX_LABEL_LENGTH = 12;

// The system button ignores taps while a pop is animating. Without the same
// guard a double tap would pop two screens.
const REPEAT_PRESS_GUARD_MS = 500;
let lastPressAt = 0;

export function HeaderBackButton({ canGoBack, label }: HeaderBackButtonProps) {
  const navigation = useNavigation();

  if (!canGoBack) {
    return null;
  }

  // Without a headerBackTitle the navigator passes the previous screen's
  // title, which can be anything; only short labels fit beside the title.
  const text = label && label.length <= MAX_LABEL_LENGTH ? label : 'Back';

  return (
    <Pressable
      onPress={() => {
        const now = Date.now();
        if (now - lastPressAt < REPEAT_PRESS_GUARD_MS) {
          return;
        }
        lastPressAt = now;
        if (navigation.canGoBack()) {
          navigation.goBack();
        }
      }}
      hitSlop={12}
      accessibilityRole="button"
      accessibilityLabel={text}
      testID="header-back-button"
      style={({ pressed }) => [styles.button, pressed && styles.pressed]}
    >
      <Ionicons name="chevron-back" size={22} color={colors.text.primary} />
      <Text style={styles.label} numberOfLines={1} allowFontScaling={false}>
        {text}
      </Text>
    </Pressable>
  );
}

/** The system back button is only broken where the iOS 26+ code path runs. */
export const usesJsHeaderBackButton =
  Platform.OS === 'ios' && parseInt(String(Platform.Version), 10) >= 26;

/**
 * Spread into a Stack's `screenOptions`. Every native stack needs it, nested
 * ones included, because each stack draws its own header.
 */
export const headerBackButtonOptions = usesJsHeaderBackButton
  ? {
      headerLeft: (props: HeaderBackButtonProps) => <HeaderBackButton {...props} />,
    }
  : {};

const styles = StyleSheet.create({
  button: {
    flexDirection: 'row',
    alignItems: 'center',
    minHeight: 36,
    paddingLeft: 2,
    paddingRight: 10,
  },
  pressed: {
    opacity: 0.5,
  },
  label: {
    color: colors.text.primary,
    fontSize: 17,
    marginLeft: 2,
  },
});
