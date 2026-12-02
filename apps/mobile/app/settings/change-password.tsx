import { useState } from 'react';
import {
  View,
  Text,
  StyleSheet,
  ScrollView,
  TextInput,
  TouchableOpacity,
  Alert,
  ActivityIndicator,
} from 'react-native';
import { useRouter } from 'expo-router';
import { useAuthStore } from '../../stores/authStore';
import { colors, spacing, radius } from '../../theme';
import { MIN_PASSWORD_LENGTH, PASSWORD_HINT, getResetErrorMessage } from '../../utils/passwordReset';
import { mustChangePasswordNow } from '../../utils/passwordChangeGate';

export default function ChangePasswordScreen() {
  const router = useRouter();
  const changePassword = useAuthStore((state) => state.changePassword);
  // Signed in with an admin-issued temporary password: this screen is then the
  // only place the app lets them be until they choose their own
  const forced = useAuthStore((state) => mustChangePasswordNow(state.isAuthenticated, state.user));

  const [currentPassword, setCurrentPassword] = useState('');
  const [newPassword, setNewPassword] = useState('');
  const [confirmPassword, setConfirmPassword] = useState('');
  const [isLoading, setIsLoading] = useState(false);

  const handleChangePassword = async () => {
    // Validation
    if (!currentPassword) {
      Alert.alert('Error', 'Please enter your current password');
      return;
    }

    if (!newPassword || newPassword.length < MIN_PASSWORD_LENGTH) {
      Alert.alert('Error', `New password must be at least ${MIN_PASSWORD_LENGTH} characters`);
      return;
    }

    if (newPassword !== confirmPassword) {
      Alert.alert('Error', 'New passwords do not match');
      return;
    }

    try {
      setIsLoading(true);
      await changePassword({
        currentPassword,
        newPassword,
      });
      // The server has cleared the "must change password" mark; do the same here
      // so the app stops holding the user on this screen
      const wasForced = forced;
      const { user, setUser } = useAuthStore.getState();
      if (user?.mustChangePassword) {
        setUser({ ...user, mustChangePassword: false });
      }
      Alert.alert(
        'Success',
        'Password changed successfully. Your other devices have been signed out.',
        [{ text: 'OK', onPress: () => (wasForced ? router.replace('/(tabs)') : router.back()) }]
      );
    } catch (error: unknown) {
      // The API client rejects with a plain ApiError ({ message, statusCode }),
      // so the server's message (wrong current password, or which rule the new
      // password broke) is on .message
      const statusCode = (error as { statusCode?: unknown } | null)?.statusCode;
      if (statusCode === 401) {
        // The session itself is over; the API client has already sent the user
        // to the login screen, so an alert here would only sit on top of it
        return;
      }
      console.error('Change password failed:', error);
      Alert.alert('Error', getResetErrorMessage(error, 'Failed to change password'));
    } finally {
      setIsLoading(false);
    }
  };

  const handleSignOut = async () => {
    await useAuthStore.getState().logout();
    router.replace('/(auth)/login');
  };

  return (
    <ScrollView style={styles.container} keyboardShouldPersistTaps="handled">
      <View style={styles.header}>
        <Text style={styles.title}>Change Password</Text>
        <Text style={styles.subtitle} allowFontScaling={false}>
          {forced
            ? 'Your password was reset by an admin. Enter the temporary password you were given, then choose your own to continue.'
            : 'Enter your current password and choose a new one'}
        </Text>
      </View>

      <View style={styles.form}>
        <View style={styles.inputGroup}>
          <Text style={styles.label}>{forced ? 'Temporary Password' : 'Current Password'}</Text>
          <TextInput
            style={styles.input}
            placeholder={forced ? 'Enter the temporary password' : 'Enter current password'}
            placeholderTextColor={colors.text.muted}
            value={currentPassword}
            onChangeText={setCurrentPassword}
            secureTextEntry
            autoCapitalize="none"
          />
        </View>

        <View style={styles.inputGroup}>
          <Text style={styles.label}>New Password</Text>
          <TextInput
            style={styles.input}
            placeholder={`Enter new password (min ${MIN_PASSWORD_LENGTH} characters)`}
            placeholderTextColor={colors.text.muted}
            value={newPassword}
            onChangeText={setNewPassword}
            secureTextEntry
            autoCapitalize="none"
          />
          <Text style={styles.hint} allowFontScaling={false}>{PASSWORD_HINT}</Text>
        </View>

        <View style={styles.inputGroup}>
          <Text style={styles.label}>Confirm New Password</Text>
          <TextInput
            style={styles.input}
            placeholder="Re-enter new password"
            placeholderTextColor={colors.text.muted}
            value={confirmPassword}
            onChangeText={setConfirmPassword}
            secureTextEntry
            autoCapitalize="none"
          />
        </View>

        <TouchableOpacity
          style={[styles.submitButton, isLoading && styles.buttonDisabled]}
          onPress={handleChangePassword}
          disabled={isLoading}
        >
          {isLoading ? (
            <ActivityIndicator color={colors.bg.darkest} />
          ) : (
            <Text style={styles.submitButtonText}>Change Password</Text>
          )}
        </TouchableOpacity>

        {forced ? (
          // No way back into the app from here, but never a dead end: someone who
          // has lost the temporary password can sign out and use Forgot Password
          <TouchableOpacity style={styles.cancelButton} onPress={handleSignOut} disabled={isLoading}>
            <Text style={styles.cancelButtonText}>Sign Out</Text>
          </TouchableOpacity>
        ) : (
          <TouchableOpacity
            style={styles.cancelButton}
            onPress={() => router.back()}
            disabled={isLoading}
          >
            <Text style={styles.cancelButtonText}>Cancel</Text>
          </TouchableOpacity>
        )}
      </View>
    </ScrollView>
  );
}

const styles = StyleSheet.create({
  container: {
    flex: 1,
    backgroundColor: colors.bg.darkest,
  },
  header: {
    padding: spacing.lg,
    backgroundColor: colors.bg.dark,
    borderBottomWidth: 1,
    borderBottomColor: colors.border.default,
  },
  title: {
    fontSize: 24,
    fontWeight: 'bold',
    color: colors.text.primary,
    marginBottom: spacing.xs,
  },
  subtitle: {
    fontSize: 14,
    color: colors.text.muted,
  },
  form: {
    padding: spacing.lg,
  },
  inputGroup: {
    marginBottom: spacing.lg,
  },
  label: {
    fontSize: 14,
    fontWeight: '600',
    color: colors.text.secondary,
    marginBottom: spacing.sm,
  },
  input: {
    backgroundColor: colors.bg.elevated,
    borderRadius: radius.md,
    padding: spacing.md,
    fontSize: 16,
    color: colors.text.primary,
    borderWidth: 1,
    borderColor: colors.border.default,
  },
  hint: {
    fontSize: 12,
    color: colors.text.muted,
    marginTop: spacing.xs,
  },
  submitButton: {
    backgroundColor: colors.primary.teal,
    borderRadius: radius.lg,
    padding: spacing.md,
    alignItems: 'center',
    marginTop: spacing.md,
  },
  buttonDisabled: {
    opacity: 0.6,
  },
  submitButtonText: {
    color: colors.bg.darkest,
    fontSize: 16,
    fontWeight: '600',
  },
  cancelButton: {
    backgroundColor: 'transparent',
    borderWidth: 1,
    borderColor: colors.border.default,
    borderRadius: radius.lg,
    padding: spacing.md,
    alignItems: 'center',
    marginTop: spacing.sm,
  },
  cancelButtonText: {
    color: colors.text.secondary,
    fontSize: 16,
  },
});
