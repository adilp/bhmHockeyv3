import { Stack, useRouter, useSegments } from 'expo-router';
import { useEffect, useRef } from 'react';
import { Text, TextInput, View, AppState, Alert } from 'react-native';
import { SafeAreaProvider, useSafeAreaInsets } from 'react-native-safe-area-context';

import * as Notifications from 'expo-notifications';
import { initializeApiClient } from '@bhmhockey/api-client';
import { clearCachedDataOnSignOut } from '../stores/clearOnSignOut';
import type { WaiverSignatureDetails } from '@bhmhockey/shared';
import { getApiUrl } from '../config/api';
import { colors } from '../theme';
import { useAuthStore } from '../stores/authStore';
import { useCelebrationStore } from '../stores/celebrationStore';
import { useWaiverStore } from '../stores/waiverStore';
import { BadgeCelebrationModal, EnvBanner, WaiverAcceptanceModal } from '../components';
import { headerBackButtonOptions } from '../components/HeaderBackButton';
import { useBadgeCelebration } from '../hooks';
import {
  registerForPushNotificationsAsync,
  savePushTokenToBackend,
  addNotificationReceivedListener,
  addNotificationResponseReceivedListener,
  getLastNotificationResponse,
  handleNotificationData,
  handleForegroundNotification,
} from '../utils/notifications';
import {
  getInitialDeepLink,
  addDeepLinkListener,
  handleDeepLink,
} from '../utils/deepLinks';
import { useOtaUpdates } from '../hooks';
import { CHANGE_PASSWORD_ROUTE, shouldRedirectToChangePassword } from '../utils/passwordChangeGate';
import {
  VERIFY_EMAIL_ROUTE,
  mustVerifyEmailNow,
  shouldRedirectToVerifyEmail,
} from '../utils/emailVerificationGate';

// Disable font scaling globally to prevent text overflow on devices with large font settings
// This must be set before any components render
// Note: defaultProps is deprecated in RN 0.76+ types but still works at runtime
// @ts-expect-error defaultProps removed from RN types but still functional
Text.defaultProps = Text.defaultProps || {};
// @ts-expect-error defaultProps removed from RN types but still functional
Text.defaultProps.allowFontScaling = false;

// @ts-expect-error defaultProps removed from RN types but still functional
TextInput.defaultProps = TextInput.defaultProps || {};
// @ts-expect-error defaultProps removed from RN types but still functional
TextInput.defaultProps.allowFontScaling = false;

function RootLayoutContent() {
  const insets = useSafeAreaInsets();
  const { isAuthenticated } = useAuthStore();
  const { fetchUncelebrated } = useCelebrationStore();
  const isShowingCelebration = useCelebrationStore((state) => state.isShowingCelebration);
  const { currentBadge, remaining, dismiss, navigateToTrophyCase } = useBadgeCelebration();
  const pendingWaivers = useWaiverStore((state) => state.pendingWaivers);
  const fetchPendingWaivers = useWaiverStore((state) => state.fetchPendingWaivers);

  useOtaUpdates();

  // Signed in with an admin-issued temporary password: keep the user on Change
  // Password until it is replaced. Runs on every navigation, so a notification
  // tap or deep link cannot lead around it.
  const router = useRouter();
  const segments = useSegments();
  const currentUser = useAuthStore((state) => state.user);
  useEffect(() => {
    if (shouldRedirectToChangePassword(isAuthenticated, currentUser, segments)) {
      router.replace(CHANGE_PASSWORD_ROUTE);
    } else if (shouldRedirectToVerifyEmail(isAuthenticated, currentUser, segments)) {
      // A new account that has not confirmed its email address yet: the
      // server refuses everything but looking around until it does
      router.replace(VERIFY_EMAIL_ROUTE);
    }
  }, [isAuthenticated, currentUser, segments, router]);
  const awaitingEmailConfirmation = mustVerifyEmailNow(isAuthenticated, currentUser);
  const notificationListener = useRef<Notifications.Subscription | null>(null);
  const responseListener = useRef<Notifications.Subscription | null>(null);
  const lastHandledNotificationId = useRef<string | null>(null);
  const deepLinkListener = useRef<ReturnType<typeof addDeepLinkListener> | null>(null);
  const lastHandledDeepLink = useRef<string | null>(null);

  // Whenever the session ends (log out, account deleted, login refused by the
  // server), drop every cached game, organization and notification so the next
  // person to sign in on this phone starts clean
  useEffect(() => clearCachedDataOnSignOut(), []);

  useEffect(() => {
    // Initialize API client on app startup
    initializeApiClient({
      baseURL: getApiUrl(),
      onAuthError: () => {
        // When 401 occurs, update Zustand store to trigger redirect to login
        console.log('🔒 Auth error (401) - logging out user');
        useAuthStore.setState({
          user: null,
          isAuthenticated: false,
          isLoading: false,
        });
      },
    });
  }, []);

  // Handle deep links (cold start and while app is running)
  useEffect(() => {
    // Handle cold start: app launched via deep link while killed
    getInitialDeepLink().then((url) => {
      if (!url) {
        return;
      }

      console.log('🔗 Initial deep link detected:', url);

      // Prevent duplicate handling
      if (lastHandledDeepLink.current === url) {
        return;
      }

      lastHandledDeepLink.current = url;

      // Delay navigation to ensure app is fully mounted
      setTimeout(() => {
        handleDeepLink(url);
      }, 500);
    });

    // Handle deep links while app is running (foreground or background)
    deepLinkListener.current = addDeepLinkListener((url) => {
      console.log('🔗 Deep link received while app running:', url);

      // Prevent duplicate handling
      if (lastHandledDeepLink.current === url) {
        return;
      }

      lastHandledDeepLink.current = url;
      handleDeepLink(url);
    });

    return () => {
      deepLinkListener.current?.remove();
    };
  }, []);

  // Set up push notifications when authenticated
  // Runs in _layout.tsx which stays mounted for the entire app lifecycle
  useEffect(() => {
    if (!isAuthenticated) {
      return;
    }

    registerForPushNotificationsAsync().then((token) => {
      if (token) {
        savePushTokenToBackend(token);
      }
    });

    // Handle cold start: app launched by tapping notification while killed
    // Catches the notification that addNotificationResponseReceivedListener misses
    getLastNotificationResponse().then((response) => {
      if (!response) {
        return;
      }

      const notificationId = response.notification.request.identifier;
      if (lastHandledNotificationId.current === notificationId) {
        return;
      }

      lastHandledNotificationId.current = notificationId;
      const data = response.notification.request.content.data;

      // Delay navigation to ensure app is fully mounted
      setTimeout(() => {
        handleNotificationData(data);
      }, 500);
    });

    notificationListener.current = addNotificationReceivedListener((notification) => {
      const data = notification.request.content.data;
      handleForegroundNotification(data);
    });

    responseListener.current = addNotificationResponseReceivedListener((response) => {
      const notificationId = response.notification.request.identifier;
      if (lastHandledNotificationId.current === notificationId) {
        return;
      }

      lastHandledNotificationId.current = notificationId;
      const data = response.notification.request.content.data;
      handleNotificationData(data);
    });

    return () => {
      notificationListener.current?.remove();
      responseListener.current?.remove();
    };
  }, [isAuthenticated]);

  // Blocking waiver gate: on app open, foreground, and after login, check for
  // orgs where the user holds an upcoming registration but hasn't accepted the
  // current waiver. Non-empty queue renders a non-dismissible modal below.
  useEffect(() => {
    if (!isAuthenticated) {
      useWaiverStore.getState().reset();
      return;
    }

    // Fetch on mount / after login
    fetchPendingWaivers();

    // Re-check whenever the app comes to the foreground
    const subscription = AppState.addEventListener('change', (nextAppState) => {
      if (nextAppState === 'active') {
        fetchPendingWaivers();
      }
    });

    return () => {
      subscription.remove();
    };
  }, [isAuthenticated, fetchPendingWaivers]);

  // Accept-or-leave handlers for the blocking gate (one org at a time, queued)
  const currentPendingWaiver = pendingWaivers.length > 0 ? pendingWaivers[0] : null;

  const handleGateAgree = async (signature: WaiverSignatureDetails) => {
    if (!currentPendingWaiver) return;
    const ok = await useWaiverStore
      .getState()
      .acceptWaiver(currentPendingWaiver.organizationId, currentPendingWaiver.waiver.id, signature);
    if (!ok) {
      Alert.alert(
        'Error',
        useWaiverStore.getState().error || 'Failed to accept waiver. Please try again.'
      );
    }
  };

  const handleGateLeave = () => {
    if (!currentPendingWaiver) return;
    const { organizationId, organizationName } = currentPendingWaiver;
    Alert.alert(
      'Leave Organization',
      `If you leave ${organizationName} you will lose your registration for any upcoming events. This cannot be undone.`,
      [
        { text: 'Cancel', style: 'cancel' },
        {
          text: 'Leave',
          style: 'destructive',
          onPress: async () => {
            const ok = await useWaiverStore.getState().leaveOrganization(organizationId);
            if (!ok) {
              Alert.alert(
                'Error',
                useWaiverStore.getState().error || 'Failed to leave organization. Please try again.'
              );
            }
          },
        },
      ]
    );
  };

  // AppState listener for badge celebration queue
  // Checks for uncelebrated badges when app comes to foreground
  useEffect(() => {
    if (!isAuthenticated) {
      return;
    }

    // Fetch on mount when authenticated
    fetchUncelebrated();

    // Listen for app state changes
    const subscription = AppState.addEventListener('change', (nextAppState) => {
      if (nextAppState === 'active') {
        // App came to foreground - check for uncelebrated badges
        fetchUncelebrated();
      }
    });

    return () => {
      subscription.remove();
    };
  }, [isAuthenticated, fetchUncelebrated]);

  return (
    <View style={{ flex: 1, paddingTop: insets.top, backgroundColor: colors.bg.darkest }}>
      <EnvBanner />

      {/* Blocking waiver gate - non-dismissible, one org at a time until the
          queue is empty. Accept or leave are the only ways forward. */}
      {isAuthenticated && !awaitingEmailConfirmation && currentPendingWaiver && (
        <WaiverAcceptanceModal
          visible
          organizationName={currentPendingWaiver.organizationName}
          waiver={currentPendingWaiver.waiver}
          onAgree={handleGateAgree}
          onLeaveOrganization={handleGateLeave}
        />
      )}

      {/* Badge celebration modal - shown when uncelebrated badges exist */}
      {isShowingCelebration && !awaitingEmailConfirmation && currentBadge && (
        <BadgeCelebrationModal
          badge={currentBadge}
          remaining={remaining}
          onDismiss={dismiss}
          onViewTrophyCase={navigateToTrophyCase}
        />
      )}
      <Stack
        screenOptions={{
          headerStyle: {
            backgroundColor: colors.bg.dark,
          },
          headerTintColor: colors.primary.teal,
          headerTitleStyle: {
            color: colors.text.primary,
            fontWeight: '600',
          },
          contentStyle: {
            backgroundColor: colors.bg.darkest,
          },
          headerBackTitle: 'Back',
          ...headerBackButtonOptions,
        }}
      >
        <Stack.Screen name="(tabs)" options={{ headerShown: false }} />
        <Stack.Screen name="(auth)" options={{ headerShown: false }} />
        <Stack.Screen name="index" options={{ headerShown: false }} />
        {/* Event screens */}
        <Stack.Screen name="events/create" options={{ title: 'Create Event', presentation: 'modal' }} />
        <Stack.Screen name="events/edit" options={{ title: 'Edit Event' }} />
        <Stack.Screen name="events/[id]/index" options={{ title: 'Event' }} />
        {/* Organization screens */}
        <Stack.Screen name="organizations/create" options={{ title: 'Create Organization', presentation: 'modal' }} />
        <Stack.Screen name="organizations/[id]" options={{ title: 'Organization' }} />
        <Stack.Screen name="organizations/edit" options={{ title: 'Edit Organization' }} />
        <Stack.Screen name="organizations/[id]/leaderboard" options={{ title: 'Leaderboard' }} />
        <Stack.Screen name="organizations/[id]/league/index" options={{ title: 'League' }} />
        <Stack.Screen name="organizations/[id]/league/season" options={{ title: 'Season' }} />
        <Stack.Screen name="organizations/[id]/league/schedule" options={{ title: 'Schedule' }} />
        <Stack.Screen name="organizations/[id]/league/schedule-entry" options={{ title: 'Add Games' }} />
        <Stack.Screen name="organizations/[id]/league/team/[teamId]" options={{ title: 'Team' }} />
        <Stack.Screen name="organizations/[id]/league/past/index" options={{ title: 'Past Seasons' }} />
        <Stack.Screen name="organizations/[id]/league/past/[seasonId]" options={{ title: 'Past Season' }} />
        <Stack.Screen name="players/[id]" options={{ title: 'Player' }} />
        {/* Tournament screens */}
        <Stack.Screen name="tournaments/create" options={{ title: 'Create Tournament' }} />
        <Stack.Screen name="tournaments/[id]/index" options={{ title: 'Tournament' }} />
        <Stack.Screen name="tournaments/[id]/bracket" options={{ title: 'Bracket' }} />
        <Stack.Screen name="tournaments/[id]/schedule" options={{ title: 'Schedule' }} />
        <Stack.Screen name="tournaments/[id]/standings" options={{ title: 'Standings' }} />
        <Stack.Screen name="tournaments/[id]/register" options={{ title: 'Register' }} />
        <Stack.Screen name="tournaments/[id]/teams" options={{ title: 'Teams' }} />
        <Stack.Screen name="tournaments/[id]/teams/create" options={{ title: 'Create Team' }} />
        <Stack.Screen name="tournaments/[id]/teams/[teamId]/index" options={{ title: 'Team' }} />
        <Stack.Screen name="tournaments/[id]/match/[matchId]" options={{ title: 'Match Details' }} />
        <Stack.Screen name="tournaments/[id]/manage/index" options={{ title: 'Manage Tournament' }} />
        <Stack.Screen name="tournaments/[id]/manage/settings" options={{ title: 'Settings' }} />
        <Stack.Screen name="tournaments/[id]/manage/questions" options={{ title: 'Custom Questions' }} />
        <Stack.Screen name="tournaments/[id]/manage/registrations" options={{ title: 'Registrations' }} />
        <Stack.Screen name="tournaments/[id]/manage/teams" options={{ title: 'Manage Teams' }} />
        <Stack.Screen name="tournaments/[id]/manage/admins" options={{ title: 'Admins' }} />
        <Stack.Screen name="tournaments/[id]/manage/standings" options={{ title: 'Manage Standings' }} />
        <Stack.Screen name="tournaments/[id]/manage/audit" options={{ title: 'Audit Log' }} />
        {/* admin and settings are nested stacks; this stack draws their only header */}
        <Stack.Screen name="admin" options={{ title: 'Admin Panel' }} />
        <Stack.Screen name="settings" options={{ title: 'Change Password' }} />
        <Stack.Screen name="verify-email" options={{ headerShown: false, gestureEnabled: false }} />
      </Stack>
    </View>
  );
}

export default function RootLayout() {
  return (
    <SafeAreaProvider>
      <RootLayoutContent />
    </SafeAreaProvider>
  );
}
