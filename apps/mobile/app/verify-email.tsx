import { useEffect, useState } from 'react';
import {
  View,
  Text,
  TextInput,
  TouchableOpacity,
  StyleSheet,
  ActivityIndicator,
  KeyboardAvoidingView,
  Platform,
  ScrollView,
  AppState,
} from 'react-native';
import { useRouter } from 'expo-router';
import { useAuthStore } from '../stores/authStore';
import { colors, spacing, radius } from '../theme';
import { getErrorMessage } from '../utils/errors';
import {
  VERIFICATION_CODE_LENGTH,
  mustVerifyEmailNow,
  normalizeVerificationCode,
} from '../utils/emailVerificationGate';
import { routeAfterSignIn } from '../utils/passwordChangeGate';

/**
 * Confirm the email address on a new account.
 *
 * Signing up emails a 6-digit code and a link. The code is typed here; the
 * link opens a web page with a Confirm button, so it works from any device.
 * Until one of them is used the server refuses everything but looking around,
 * and the guard in app/_layout.tsx keeps the user on this screen.
 */
export default function VerifyEmailScreen() {
  const router = useRouter();
  const user = useAuthStore((state) => state.user);
  const isAuthenticated = useAuthStore((state) => state.isAuthenticated);
  const confirmEmail = useAuthStore((state) => state.confirmEmail);
  const resendVerificationEmail = useAuthStore((state) => state.resendVerificationEmail);
  const refreshUser = useAuthStore((state) => state.refreshUser);
  const logout = useAuthStore((state) => state.logout);

  const [code, setCode] = useState('');
  const [loading, setLoading] = useState(false);
  const [notice, setNotice] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);

  const stillNeeded = mustVerifyEmailNow(isAuthenticated, user);

  // Confirmed (here, or from the link): carry on into the app
  useEffect(() => {
    if (isAuthenticated && !stillNeeded) {
      router.replace(routeAfterSignIn(user));
    }
  }, [isAuthenticated, stillNeeded, user, router]);

  // The link is confirmed in a browser or the mail app. Coming back to the
  // app is the moment to ask the server whether that happened.
  useEffect(() => {
    const subscription = AppState.addEventListener('change', (nextAppState) => {
      if (nextAppState === 'active') {
        refreshUser();
      }
    });
    return () => subscription.remove();
  }, [refreshUser]);

  const submitCode = async () => {
    if (code.length !== VERIFICATION_CODE_LENGTH) {
      setError(`Enter the ${VERIFICATION_CODE_LENGTH}-digit code from the email`);
      return;
    }

    setError(null);
    setNotice(null);
    setLoading(true);
    try {
      await confirmEmail(code);
    } catch (e) {
      setError(getErrorMessage(e, 'Could not confirm your email. Please try again.'));
    } finally {
      setLoading(false);
    }
  };

  const sendAgain = async () => {
    setError(null);
    setNotice(null);
    setLoading(true);
    try {
      setNotice(await resendVerificationEmail());
      setCode('');
    } catch (e) {
      setError(getErrorMessage(e, 'Could not send the email. Please try again.'));
    } finally {
      setLoading(false);
    }
  };

  const checkLink = async () => {
    setError(null);
    setNotice(null);
    setLoading(true);
    await refreshUser();
    setLoading(false);
    if (mustVerifyEmailNow(useAuthStore.getState().isAuthenticated, useAuthStore.getState().user)) {
      setNotice("Not confirmed yet. Open the link in the email and press Confirm, or enter the code here.");
    }
  };

  const signOut = async () => {
    await logout();
    router.replace('/(auth)/login');
  };

  return (
    <KeyboardAvoidingView
      style={styles.container}
      behavior={Platform.OS === 'ios' ? 'padding' : 'height'}
    >
      <ScrollView contentContainerStyle={styles.scrollContent} keyboardShouldPersistTaps="handled">
        <View style={styles.header}>
          <Text style={styles.title} allowFontScaling={false}>Confirm Your Email</Text>
          <Text style={styles.subtitle} allowFontScaling={false}>
            {`We sent an email${user?.email ? ` to ${user.email}` : ''}. Enter its ${VERIFICATION_CODE_LENGTH}-digit code here, or open the link in the email and press Confirm.`}
          </Text>
        </View>

        {notice && (
          <View style={styles.notice}>
            <Text style={styles.noticeText} allowFontScaling={false}>{notice}</Text>
          </View>
        )}

        <View style={styles.form}>
          <View style={styles.field}>
            <Text style={styles.label} allowFontScaling={false}>{VERIFICATION_CODE_LENGTH}-Digit Code</Text>
            <TextInput
              style={[styles.input, styles.codeInput]}
              placeholder="123456"
              placeholderTextColor={colors.text.muted}
              value={code}
              onChangeText={(value) => setCode(normalizeVerificationCode(value))}
              keyboardType="number-pad"
              autoComplete="one-time-code"
              textContentType="oneTimeCode"
              maxLength={VERIFICATION_CODE_LENGTH + 2}
              editable={!loading}
              allowFontScaling={false}
            />
          </View>

          {error && (
            <Text style={styles.error} allowFontScaling={false}>{error}</Text>
          )}

          <TouchableOpacity
            style={[styles.button, loading && styles.buttonDisabled]}
            onPress={submitCode}
            disabled={loading}
          >
            {loading ? (
              <ActivityIndicator color={colors.bg.darkest} />
            ) : (
              <Text style={styles.buttonText} allowFontScaling={false}>Confirm Email</Text>
            )}
          </TouchableOpacity>

          <TouchableOpacity style={styles.secondaryAction} onPress={checkLink} disabled={loading}>
            <Text style={styles.link} allowFontScaling={false}>I used the link in the email</Text>
          </TouchableOpacity>

          <TouchableOpacity style={styles.secondaryAction} onPress={sendAgain} disabled={loading}>
            <Text style={styles.link} allowFontScaling={false}>Send a new email</Text>
          </TouchableOpacity>

          <Text style={styles.hint} allowFontScaling={false}>
            Nothing in your inbox? Check your spam folder. If the address above is wrong, sign out and sign up again with the right one.
          </Text>

          <TouchableOpacity style={styles.secondaryAction} onPress={signOut} disabled={loading}>
            <Text style={styles.mutedLink} allowFontScaling={false}>Sign Out</Text>
          </TouchableOpacity>
        </View>
      </ScrollView>
    </KeyboardAvoidingView>
  );
}

const styles = StyleSheet.create({
  container: {
    flex: 1,
    backgroundColor: colors.bg.darkest,
  },
  scrollContent: {
    flexGrow: 1,
    justifyContent: 'center',
    padding: spacing.lg,
  },
  header: {
    marginBottom: spacing.xl,
    alignItems: 'center',
  },
  title: {
    fontSize: 28,
    fontWeight: 'bold',
    marginBottom: spacing.sm,
    color: colors.text.primary,
    textAlign: 'center',
  },
  subtitle: {
    fontSize: 15,
    color: colors.text.muted,
    textAlign: 'center',
    lineHeight: 21,
  },
  notice: {
    backgroundColor: colors.bg.elevated,
    borderRadius: radius.md,
    borderWidth: 1,
    borderColor: colors.border.default,
    padding: spacing.md,
    marginBottom: spacing.lg,
  },
  noticeText: {
    fontSize: 14,
    color: colors.text.secondary,
    lineHeight: 20,
  },
  form: {
    width: '100%',
  },
  field: {
    marginBottom: spacing.lg,
  },
  label: {
    fontSize: 14,
    fontWeight: '600',
    marginBottom: spacing.sm,
    color: colors.text.secondary,
  },
  input: {
    backgroundColor: colors.bg.elevated,
    borderWidth: 1,
    borderColor: colors.border.default,
    borderRadius: radius.md,
    padding: spacing.md,
    fontSize: 16,
    color: colors.text.primary,
  },
  codeInput: {
    fontSize: 24,
    letterSpacing: 8,
    textAlign: 'center',
  },
  error: {
    color: colors.status.error,
    fontSize: 14,
    marginBottom: spacing.md,
    textAlign: 'center',
  },
  button: {
    backgroundColor: colors.primary.teal,
    borderRadius: radius.md,
    padding: spacing.md,
    alignItems: 'center',
    marginTop: spacing.sm,
  },
  buttonDisabled: {
    opacity: 0.6,
  },
  buttonText: {
    color: colors.bg.darkest,
    fontSize: 16,
    fontWeight: '600',
  },
  secondaryAction: {
    alignItems: 'center',
    marginTop: spacing.lg,
  },
  link: {
    fontSize: 14,
    color: colors.primary.teal,
    fontWeight: '600',
  },
  mutedLink: {
    fontSize: 14,
    color: colors.text.muted,
  },
  hint: {
    fontSize: 13,
    color: colors.text.muted,
    textAlign: 'center',
    lineHeight: 19,
    marginTop: spacing.lg,
  },
});
