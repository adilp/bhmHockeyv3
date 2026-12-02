import { useEffect } from 'react';
import { ActivityIndicator, Alert, AppState, StyleSheet, Text, TouchableOpacity, View } from 'react-native';
import { Redirect } from 'expo-router';
import { useAuthStore } from '../stores/authStore';
import { colors, radius, spacing, typography } from '../theme';
import { routeAfterSignIn } from '../utils/passwordChangeGate';

// How often to re-try on its own while the "can't reach the server" screen is up.
const AUTO_RETRY_MS = 5000;

export default function IndexScreen() {
  const isAuthenticated = useAuthStore((state) => state.isAuthenticated);
  const isLoading = useAuthStore((state) => state.isLoading);
  const isServerUnreachable = useAuthStore((state) => state.isServerUnreachable);
  const user = useAuthStore((state) => state.user);
  const checkAuth = useAuthStore((state) => state.checkAuth);
  const forgetSession = useAuthStore((state) => state.forgetSession);

  useEffect(() => {
    console.log('🔍 Index: checking auth...');
    checkAuth();
  }, []);

  // While the server can't be reached, keep trying quietly: on a timer and
  // whenever the app comes back to the foreground. The saved login is intact,
  // so the first success goes straight into the app.
  useEffect(() => {
    if (!isServerUnreachable) {
      return;
    }

    const timer = setInterval(() => {
      if (AppState.currentState === 'active') {
        checkAuth({ quiet: true });
      }
    }, AUTO_RETRY_MS);

    const subscription = AppState.addEventListener('change', (nextAppState) => {
      if (nextAppState === 'active') {
        checkAuth({ quiet: true });
      }
    });

    return () => {
      clearInterval(timer);
      subscription.remove();
    };
  }, [isServerUnreachable, checkAuth]);

  // Note: Push notification listeners are set up in _layout.tsx
  // which stays mounted for the entire app lifecycle

  // Show loading while checking authentication
  if (isLoading) {
    return (
      <View style={styles.container}>
        <ActivityIndicator size="large" color={colors.primary.teal} />
      </View>
    );
  }

  // Redirect based on authentication status
  if (isAuthenticated) {
    // A temporary password still has to be replaced, however often the app is restarted
    return <Redirect href={routeAfterSignIn(user)} />;
  }

  // Logged in, but the server didn't answer. Do not send them to the login
  // form: their login is still saved and will work once the server answers.
  if (isServerUnreachable) {
    const confirmSignOut = () => {
      Alert.alert(
        'Sign out?',
        'You will need your email and password to sign back in.',
        [
          { text: 'Cancel', style: 'cancel' },
          { text: 'Sign Out', style: 'destructive', onPress: () => forgetSession() },
        ]
      );
    };

    return (
      <View style={styles.container}>
        <Text style={styles.title} allowFontScaling={false}>
          Can't reach BHM Hockey
        </Text>
        <Text style={styles.message} allowFontScaling={false}>
          Check your connection. You're still signed in, and the app will open as soon as it
          can connect.
        </Text>
        <TouchableOpacity style={styles.button} onPress={() => checkAuth()} testID="retry-auth-button">
          <Text style={styles.buttonText} allowFontScaling={false}>
            Try Again
          </Text>
        </TouchableOpacity>
        <TouchableOpacity style={styles.linkButton} onPress={confirmSignOut} hitSlop={8}>
          <Text style={styles.linkText} allowFontScaling={false}>
            Sign out
          </Text>
        </TouchableOpacity>
      </View>
    );
  }

  return <Redirect href="/(auth)/login" />;
}

const styles = StyleSheet.create({
  container: {
    flex: 1,
    justifyContent: 'center',
    alignItems: 'center',
    backgroundColor: colors.bg.darkest,
    padding: spacing.lg,
  },
  title: {
    ...typography.screenTitle,
    textAlign: 'center',
    marginBottom: spacing.sm,
  },
  message: {
    fontSize: 16,
    lineHeight: 22,
    color: colors.text.muted,
    textAlign: 'center',
    marginBottom: spacing.xl,
  },
  button: {
    backgroundColor: colors.primary.teal,
    borderRadius: radius.md,
    padding: spacing.md,
    alignItems: 'center',
    alignSelf: 'stretch',
  },
  buttonText: {
    color: colors.bg.darkest,
    fontSize: 16,
    fontWeight: '600',
  },
  linkButton: {
    marginTop: spacing.lg,
    padding: spacing.sm,
  },
  linkText: {
    fontSize: 14,
    color: colors.text.muted,
  },
});
