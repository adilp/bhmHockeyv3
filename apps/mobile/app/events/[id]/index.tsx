import { useCallback, useState, useEffect, useRef } from 'react';
import {
  View,
  Text,
  StyleSheet,
  ActivityIndicator,
  Alert,
  ActionSheetIOS,
  Platform,
  TouchableOpacity,
} from 'react-native';
import { GestureHandlerRootView } from 'react-native-gesture-handler';
import { useLocalSearchParams, useRouter, useFocusEffect, Stack } from 'expo-router';
import { useEventStore } from '../../../stores/eventStore';
import { useAuthStore } from '../../../stores/authStore';
import { useOrganizationStore } from '../../../stores/organizationStore';
import { useWaiverStore } from '../../../stores/waiverStore';
import { openVenmoPayment } from '../../../utils/venmo';
import { promptAddToCalendar } from '../../../utils/calendar';
import {
  SegmentedControl,
  EventInfoTab,
  EventRosterTab,
  EventChatTab,
  RegistrationFooter,
  WaiverAcceptanceModal,
} from '../../../components';
import type { TabKey } from '../../../components';
import { DEFAULT_TABS } from '../../../components/event-detail/SegmentedControl';
import { EventResultsTab } from '../../../components/game-results/EventResultsTab';
import { useGameResultStore } from '../../../stores/gameResultStore';
import { hasEnded } from '../../../utils/eventTiming';
import { useLeagueStore } from '../../../stores/leagueStore';
import { LeagueLineupTab } from '../../../components/league/LeagueLineupTab';
import { colors, spacing } from '../../../theme';
import type { Position, RegistrationResultDto, WaiverSignatureDetails } from '@bhmhockey/shared';

export default function EventDetailScreen() {
  const { id } = useLocalSearchParams<{ id: string }>();
  const router = useRouter();
  const { isAuthenticated, user } = useAuthStore();
  const [selectedTab, setSelectedTab] = useState<TabKey>('info');
  const [isProcessing, setIsProcessing] = useState(false);
  const [isRefreshing, setIsRefreshing] = useState(false);
  const [waiverModalVisible, setWaiverModalVisible] = useState(false);
  const orgWaiver = useOrganizationStore((state) => state.waiver);
  const fetchWaiver = useOrganizationStore((state) => state.fetchWaiver);
  // Game results (AMP Vision): a Results segment appears only once a result is published
  const gameResult = useGameResultStore((state) => (id ? state.results[id] : undefined));
  const fetchGameResult = useGameResultStore((state) => state.fetchResult);
  const autoOpenedResultsFor = useRef<string | null>(null);
  // A league game: captains set the lineups, so no sign-up, no pickup roster tools
  const league = useLeagueStore((state) => (id ? state.myGames[id] : undefined));
  const myLeagueGamesLoaded = useLeagueStore((state) => state.myGamesLoaded);

  const {
    selectedEvent,
    isLoading,
    error,
    fetchEventById,
    register,
    cancelRegistration,
    clearSelectedEvent,
    clearError,
    markPayment,
    cancelEvent,
    publishEvent,
  } = useEventStore();

  useFocusEffect(
    useCallback(() => {
      if (id) {
        fetchEventById(id);
        // opened from a notification or link before any list loaded: learn whether it is a league game
        if (isAuthenticated && !useLeagueStore.getState().myGamesLoaded) useLeagueStore.getState().fetchMyGames();
      }
      return () => {
        clearSelectedEvent();
        clearError();
      };
    }, [id])
  );

  // Smart default tab selection - only runs when event ID changes (new event loaded)
  useEffect(() => {
    if (!selectedEvent) return;

    // Determine default tab based on user's relationship to event
    let defaultTab: TabKey = 'info';

    if (selectedEvent.canManage) {
      // Organizers default to roster
      defaultTab = 'roster';
    } else if (selectedEvent.isRegistered || selectedEvent.amIWaitlisted) {
      // Registered or waitlisted users
      if (selectedEvent.cost > 0 && selectedEvent.myPaymentStatus !== 'Verified') {
        // Unpaid users default to info (payment section)
        defaultTab = 'info';
      } else {
        // Paid users (or free events) default to roster
        defaultTab = 'roster';
      }
    }

    setSelectedTab(defaultTab);
  }, [selectedEvent?.id]); // Only re-run when viewing a different event

  // Game results: ask for a finished org game's result. Any failure (no such
  // endpoint on the server, 404, 500, timeout) leaves the screen as it was.
  const eventHasEnded = !!selectedEvent && hasEnded(selectedEvent)
    && selectedEvent.status !== 'Draft' && selectedEvent.status !== 'Cancelled'
    && !!selectedEvent.organizationId;
  useEffect(() => {
    if (id && eventHasEnded) fetchGameResult(id);
  }, [id, eventHasEnded, fetchGameResult]);

  const hasResult = gameResult?.status === 'ready' && !!gameResult.data;

  // A finished game with a published result opens on Results, once per event
  useEffect(() => {
    if (hasResult && id && autoOpenedResultsFor.current !== id) {
      autoOpenedResultsFor.current = id;
      setSelectedTab('results');
    }
  }, [hasResult, id]);

  const rosterTab = league ? { key: 'roster' as TabKey, label: 'Lineups' } : DEFAULT_TABS[1];
  const tabs = hasResult
    ? [DEFAULT_TABS[0], rosterTab, { key: 'results' as TabKey, label: 'Results' }, DEFAULT_TABS[2]]
    : [DEFAULT_TABS[0], rosterTab, DEFAULT_TABS[2]];
  // If results were showing and then went away (withdrawn, switched off), fall back to Info
  const visibleTab: TabKey = selectedTab === 'results' && !hasResult ? 'info' : selectedTab;

  const handleRefresh = async () => {
    if (!id) return;
    setIsRefreshing(true);
    try {
      await fetchEventById(id);
    } finally {
      setIsRefreshing(false);
    }
  };

  // The existing registration flow (position picker etc.). Runs after the
  // waiver gate (when required) has been satisfied.
  const proceedWithRegistration = async () => {
    if (!id || !user) return;

    const positions = user.positions;
    const positionCount = positions
      ? Object.keys(positions).filter((k) => positions[k as keyof typeof positions]).length
      : 0;

    const showResultMessage = (
      result: RegistrationResultDto | null,
      position: string
    ) => {
      if (!result) return;
      if (result.status === 'Waitlisted') {
        // Server message is payment-aware: pay-now vs don't-pay-yet
        const title = result.payEligible ? 'Please Send Payment' : 'Added to Waitlist';
        Alert.alert(title, result.message);
      } else {
        Alert.alert(
          'Success',
          `You have been registered as a ${position}!`,
          [
            { text: 'Not Now', style: 'cancel' },
            {
              text: 'Add to Calendar',
              onPress: () => {
                // selectedEvent is stale here (register just mutated it), so
                // read the fresh copy the store wrote
                const current = useEventStore.getState().selectedEvent;
                if (current) promptAddToCalendar(current);
              },
            },
          ]
        );
      }
    };

    // Single position - register directly
    if (positionCount === 1) {
      const position = positions?.goalie ? 'Goalie' : 'Skater';
      setIsProcessing(true);
      try {
        const result = await register(id, position as Position);
        showResultMessage(result, position);
      } finally {
        setIsProcessing(false);
      }
      return;
    }

    // Multiple positions - show picker
    // Note: isProcessing is set inside callbacks since ActionSheet/Alert are non-blocking
    if (Platform.OS === 'ios') {
      ActionSheetIOS.showActionSheetWithOptions(
        {
          options: ['Cancel', 'Goalie', 'Skater'],
          cancelButtonIndex: 0,
          title: 'Register as which position?',
        },
        async (buttonIndex) => {
          if (buttonIndex === 0) return; // Cancel pressed

          setIsProcessing(true);
          try {
            const position = buttonIndex === 1 ? 'Goalie' : 'Skater';
            const result = await register(id, position);
            showResultMessage(result, position);
          } finally {
            setIsProcessing(false);
          }
        }
      );
    } else {
      Alert.alert('Register as which position?', 'Select the position you want to play', [
        { text: 'Cancel', style: 'cancel' },
        {
          text: 'Goalie',
          onPress: async () => {
            setIsProcessing(true);
            try {
              const result = await register(id, 'Goalie');
              showResultMessage(result, 'Goalie');
            } finally {
              setIsProcessing(false);
            }
          },
        },
        {
          text: 'Skater',
          onPress: async () => {
            setIsProcessing(true);
            try {
              const result = await register(id, 'Skater');
              showResultMessage(result, 'Skater');
            } finally {
              setIsProcessing(false);
            }
          },
        },
      ]);
    }
  };

  const handleRegister = async () => {
    if (!id || !isAuthenticated || !user) return;

    const positions = user.positions;
    const positionCount = positions
      ? Object.keys(positions).filter((k) => positions[k as keyof typeof positions]).length
      : 0;

    if (positionCount === 0) {
      Alert.alert(
        'Set Up Profile',
        'Please set up your positions in your profile before registering for events.',
        [
          { text: 'Cancel', style: 'cancel' },
          { text: 'Go to Profile', onPress: () => router.push('/(tabs)/profile') },
        ]
      );
      return;
    }

    // Waiver gate: org events with an active waiver the user hasn't accepted
    // show the acceptance modal BEFORE registering
    if (selectedEvent?.requiresWaiverAcceptance && selectedEvent.organizationId) {
      const waiver = await fetchWaiver(selectedEvent.organizationId);
      if (waiver) {
        setWaiverModalVisible(true);
        return;
      }
      // Waiver deactivated since the event was fetched - fall through
    }

    await proceedWithRegistration();
  };

  // Agree in the registration-flow waiver modal: accept, then continue straight
  // into the registration flow (position picker etc.) in the same gesture
  const handleWaiverAgree = async (signature: WaiverSignatureDetails) => {
    if (!selectedEvent?.organizationId || !orgWaiver) return;

    const ok = await useWaiverStore
      .getState()
      .acceptWaiver(selectedEvent.organizationId, orgWaiver.id, signature);

    if (!ok) {
      setWaiverModalVisible(false);
      Alert.alert(
        'Error',
        useWaiverStore.getState().error || 'Failed to accept waiver. Please try again.'
      );
      // Refresh so a stale waiver version is replaced by the latest state
      if (id) fetchEventById(id);
      return;
    }

    setWaiverModalVisible(false);
    await proceedWithRegistration();
  };

  const handleCancelRegistration = async () => {
    if (!id) return;

    const isWaitlisted = selectedEvent?.amIWaitlisted;
    const title = isWaitlisted ? 'Leave Waitlist' : 'Cancel Registration';
    const message = isWaitlisted
      ? 'Are you sure you want to leave the waitlist?'
      : 'Are you sure you want to cancel your registration?';
    const successMessage = isWaitlisted
      ? 'You have been removed from the waitlist.'
      : 'Your registration has been cancelled.';

    Alert.alert(title, message, [
      { text: 'No', style: 'cancel' },
      {
        text: 'Yes',
        style: 'destructive',
        onPress: async () => {
          setIsProcessing(true);
          try {
            const success = await cancelRegistration(id);
            if (success) Alert.alert('Done', successMessage);
          } finally {
            setIsProcessing(false);
          }
        },
      },
    ]);
  };

  const handlePayWithVenmo = async () => {
    if (!selectedEvent || !selectedEvent.creatorVenmoHandle) {
      Alert.alert('Error', 'Organizer has not set up their Venmo handle.');
      return;
    }

    await openVenmoPayment(
      selectedEvent.creatorVenmoHandle,
      selectedEvent.cost,
      selectedEvent.name || '',
      selectedEvent.eventDate
    );
  };

  const handleMarkAsPaid = async () => {
    if (!id) return;

    Alert.alert(
      'Confirm Payment',
      'Have you completed the Venmo payment to the organizer? They will verify receipt of payment.',
      [
        { text: 'Not Yet', style: 'cancel' },
        {
          text: "Yes, I've Paid",
          onPress: async () => {
            const success = await markPayment(id);
            if (success) {
              Alert.alert(
                'Payment Marked',
                'The organizer will verify your payment. You can check your Venmo app to confirm the transaction.'
              );
            } else {
              // The store keeps the server's reason (e.g. no open spot yet - don't pay)
              Alert.alert('Error', useEventStore.getState().error || 'Failed to mark payment. Please try again.');
            }
          },
        },
      ]
    );
  };

  const handlePublishEvent = () => {
    if (!id) return;

    Alert.alert(
      'Publish Event',
      'This makes the game visible to members, opens signups, and sends them a "New Game" notification. Continue?',
      [
        { text: 'Cancel', style: 'cancel' },
        {
          text: 'Publish',
          onPress: async () => {
            setIsProcessing(true);
            try {
              const result = await publishEvent(id);
              if (result?.success) {
                Alert.alert(
                  'Event Published',
                  `The game is live. ${result.notificationsSent} member${result.notificationsSent === 1 ? '' : 's'} notified.`
                );
              } else {
                Alert.alert(
                  'Error',
                  result?.message || useEventStore.getState().error || 'Failed to publish event'
                );
              }
            } finally {
              setIsProcessing(false);
            }
          },
        },
      ]
    );
  };

  const handleDeleteEvent = () => {
    if (!id) return;

    Alert.alert(
      'Delete Event',
      'Are you sure you want to delete this event? This action cannot be undone. All registrations will be cancelled.',
      [
        { text: 'Cancel', style: 'cancel' },
        {
          text: 'Delete',
          style: 'destructive',
          onPress: async () => {
            const success = await cancelEvent(id);
            if (success) {
              Alert.alert('Event Deleted', 'The event has been cancelled.');
              router.back();
            }
          },
        },
      ]
    );
  };

  const spotsLeft = selectedEvent ? selectedEvent.maxPlayers - selectedEvent.registeredCount : 0;
  const isFull = spotsLeft <= 0;
  const isWaitlisted = selectedEvent?.amIWaitlisted;
  const canManage = selectedEvent?.canManage || false;
  // The game is over: the controls that only make sense before it are not shown
  const ended = hasEnded(selectedEvent);

  const getOrgAbbreviation = (name: string) => {
    if (!name) return 'Event';
    // initials of the words, ignoring punctuation: "AMP Pickup (demo)" -> "APD", not "AP("
    const words = name.split(' ').map((w) => w.replace(/[^A-Za-z0-9]/g, '')).filter(Boolean);
    if (words.length > 1) {
      return words
        .slice(0, 3)
        .map((w) => w[0])
        .join('')
        .toUpperCase();
    }
    return name.slice(0, 3).toUpperCase();
  };

  const renderTabContent = () => {
    if (!selectedEvent || !id) return null;

    switch (visibleTab) {
      case 'info':
        return (
          <EventInfoTab
            event={selectedEvent}
            canManage={canManage}
            onPayWithVenmo={handlePayWithVenmo}
            onMarkAsPaid={handleMarkAsPaid}
            onCancelRegistration={handleCancelRegistration}
            onRefresh={handleRefresh}
            isRefreshing={isRefreshing}
            hasEnded={ended}
            league={league}
          />
        );
      case 'roster':
        if (league) return <LeagueLineupTab eventId={id} hasEnded={ended} />;
        return (
          <EventRosterTab
            eventId={id}
            event={selectedEvent}
            canManage={canManage}
            onPublishEvent={handlePublishEvent}
            hasEnded={ended}
          />
        );
      case 'chat':
        return <EventChatTab event={selectedEvent} />;
      case 'results':
        return (
          <EventResultsTab
            eventId={id}
            eventDate={selectedEvent.eventDate}
            result={gameResult?.data ?? null}
            currentUserId={user?.id}
          />
        );
      default:
        return null;
    }
  };

  const headerTitle = league
    ? `${league.team1.name} vs ${league.team2.name}`
    : selectedEvent
      ? getOrgAbbreviation(selectedEvent.organizationName || '')
      : 'Event';

  return (
    <GestureHandlerRootView style={styles.container}>
      <Stack.Screen
        options={{
          title: headerTitle,
          headerStyle: { backgroundColor: colors.bg.dark },
          headerTintColor: colors.text.primary,
          headerBackTitle: 'Back',
          // a league game is moved or cancelled from the league's schedule, not the pickup editor
          headerRight: canManage && !league
            ? () => (
                <TouchableOpacity
                  onPress={() => router.push(`/events/edit?id=${selectedEvent?.id}`)}
                  style={styles.headerButton}
                >
                  <Text style={styles.headerButtonText}>Edit</Text>
                </TouchableOpacity>
              )
            : undefined,
        }}
      />

      {isLoading || !selectedEvent ? (
        <View style={styles.centered}>
          <ActivityIndicator size="large" color={colors.primary.teal} />
          <Text style={styles.loadingText}>Loading event...</Text>
        </View>
      ) : error ? (
        <View style={styles.centered}>
          <Text style={styles.errorText}>{error}</Text>
        </View>
      ) : (
        <View style={styles.content}>
          {/* Segmented Control */}
          <SegmentedControl selectedTab={visibleTab} onTabChange={setSelectedTab} tabs={tabs} />

          {/* Tab Content */}
          <View style={styles.tabContent}>{renderTabContent()}</View>

          {/* Registration Footer: none on a league game (nor until we know it is not one) */}
          {!league && (myLeagueGamesLoaded || !isAuthenticated || !selectedEvent.organizationId) && <RegistrationFooter
            isAuthenticated={isAuthenticated}
            isRegistered={selectedEvent.isRegistered}
            isWaitlisted={isWaitlisted || false}
            isFull={isFull}
            isProcessing={isProcessing}
            onRegister={handleRegister}
            isDraft={selectedEvent.status === 'Draft'}
            hasEnded={ended}
          />}

          {/* Waiver acceptance modal (registration flow) - decline returns to the event */}
          {orgWaiver && (
            <WaiverAcceptanceModal
              visible={waiverModalVisible}
              organizationName={selectedEvent.organizationName || 'Organization'}
              waiver={orgWaiver}
              onAgree={handleWaiverAgree}
              onClose={() => setWaiverModalVisible(false)}
            />
          )}
        </View>
      )}
    </GestureHandlerRootView>
  );
}

const styles = StyleSheet.create({
  container: {
    flex: 1,
    backgroundColor: colors.bg.darkest,
  },
  content: {
    flex: 1,
  },
  centered: {
    flex: 1,
    justifyContent: 'center',
    alignItems: 'center',
    padding: spacing.lg,
    backgroundColor: colors.bg.darkest,
  },
  loadingText: {
    marginTop: spacing.sm,
    fontSize: 16,
    color: colors.text.muted,
  },
  errorText: {
    fontSize: 16,
    color: colors.status.error,
    textAlign: 'center',
  },
  tabContent: {
    flex: 1,
  },
  headerButton: {
    paddingHorizontal: spacing.sm,
    paddingVertical: spacing.xs,
  },
  headerButtonText: {
    color: colors.primary.teal,
    fontSize: 16,
    fontWeight: '600',
  },
});
