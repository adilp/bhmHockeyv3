import { useEffect, useState, useCallback } from 'react';
import {
  View,
  Text,
  ScrollView,
  StyleSheet,
  TouchableOpacity,
  ActivityIndicator,
  Alert,
} from 'react-native';
import { useLocalSearchParams, useRouter, Stack, useFocusEffect } from 'expo-router';
import { Ionicons } from '@expo/vector-icons';
import { organizationService } from '@bhmhockey/api-client';
import { useOrganizationStore } from '../../stores/organizationStore';
import { useAuthStore } from '../../stores/authStore';
import { useWaiverStore } from '../../stores/waiverStore';
import { Badge, SkillLevelBadges, BadgeIconsRow, MemberDetailModal } from '../../components';
import { colors, spacing, radius } from '../../theme';
import { shareOrganizationInvite } from '../../utils/share';
import type { Organization, OrganizationMember } from '@bhmhockey/shared';
import { OrgResultsSection } from '../../components/game-results/OrgResultsSection';
import { getErrorMessage } from '../../utils/errors';
import { useLeagueStore } from '../../stores/leagueStore';
import { TeamChip } from '../../components/league/TeamChip';
import { formatLocalDate } from '../../utils/league';

export default function OrganizationDetailScreen() {
  const { id } = useLocalSearchParams<{ id: string }>();
  const router = useRouter();
  const { user } = useAuthStore();

  const { subscribe, unsubscribe, deleteOrganization } = useOrganizationStore();

  const [organization, setOrganization] = useState<Organization | null>(null);
  const [members, setMembers] = useState<OrganizationMember[]>([]);
  const [isLoading, setIsLoading] = useState(true);
  const [isLoadingMembers, setIsLoadingMembers] = useState(false);
  const [isProcessing, setIsProcessing] = useState(false);
  const [showMembers, setShowMembers] = useState(true);
  const [selectedMember, setSelectedMember] = useState<OrganizationMember | null>(null);
  const [showMemberDetail, setShowMemberDetail] = useState(false);
  const orgSettings = useLeagueStore((state) => (id ? state.settings[id] : undefined));
  const season = useLeagueStore((state) => (id ? state.currentSeason[id] : undefined));

  useFocusEffect(
    useCallback(() => {
      loadOrganization();
    }, [id])
  );

  const loadOrganization = async () => {
    if (!id) return;

    setIsLoading(true);
    try {
      const org = await organizationService.getById(id);
      setOrganization(org);

      // Type and league: read beside the organization (not part of it, for installed apps)
      useLeagueStore.getState().fetchSettings(id).then((settings) => {
        if (settings?.type === 'League' && (org.isSubscribed || org.isAdmin)) {
          useLeagueStore.getState().fetchCurrentSeason(id);
        }
      });

      // Load members for all subscribers (not just admins)
      if (org.isSubscribed || org.isAdmin) {
        loadMembers();
      }
    } catch (error) {
      Alert.alert('Error', getErrorMessage(error, 'Failed to load organization'));
      router.back();
    } finally {
      setIsLoading(false);
    }
  };

  const loadMembers = async () => {
    if (!id) return;

    setIsLoadingMembers(true);
    try {
      const membersList = await organizationService.getMembers(id);
      setMembers(membersList);
    } catch (error) {
      console.log('Failed to load members:', error);
    } finally {
      setIsLoadingMembers(false);
    }
  };

  const handleSubscriptionToggle = async () => {
    if (!organization) return;

    if (!user) {
      Alert.alert('Login Required', 'Please log in to subscribe', [
        { text: 'Cancel', style: 'cancel' },
        { text: 'Login', onPress: () => router.push('/(auth)/login') },
      ]);
      return;
    }

    if (organization.isSubscribed) {
      // Leaving uses the leave endpoint (not plain unsubscribe) so upcoming
      // registrations are cancelled too - same semantics as the waiver gate
      Alert.alert(
        'Leave Organization',
        `Leave ${organization.name}? You will lose your registration for any upcoming events with this organization.`,
        [
          { text: 'Cancel', style: 'cancel' },
          {
            text: 'Leave',
            style: 'destructive',
            onPress: async () => {
              setIsProcessing(true);
              try {
                const ok = await useWaiverStore.getState().leaveOrganization(organization.id);
                if (!ok) {
                  Alert.alert(
                    'Error',
                    useWaiverStore.getState().error || 'Failed to leave organization'
                  );
                  return;
                }
                setOrganization({
                  ...organization,
                  isSubscribed: false,
                  subscriberCount: Math.max(0, organization.subscriberCount - 1),
                });
              } finally {
                setIsProcessing(false);
              }
            },
          },
        ]
      );
      return;
    }

    // A denied user can never ask again - the server rejects a repeat request
    if (organization.myJoinRequestStatus === 'Denied') {
      Alert.alert(
        'Request Declined',
        `Your request to join ${organization.name} was declined. Contact an organizer if you think this is a mistake.`
      );
      return;
    }

    setIsProcessing(true);
    try {
      const result = await subscribe(organization.id);

      if (!result) {
        Alert.alert('Error', useOrganizationStore.getState().error || 'Failed to join organization');
        return;
      }

      if (result.status === 'JoinRequestPending') {
        setOrganization({ ...organization, myJoinRequestStatus: 'Pending' });
        Alert.alert('Request Sent', result.message);
        return;
      }

      setOrganization({
        ...organization,
        isSubscribed: true,
        subscriberCount: organization.subscriberCount + 1,
      });
    } catch (error) {
      Alert.alert('Error', getErrorMessage(error, 'Failed to update subscription'));
    } finally {
      setIsProcessing(false);
    }
  };

  const handleMemberPress = (member: OrganizationMember) => {
    setSelectedMember(member);
    setShowMemberDetail(true);
  };

  const handlePromoteToAdmin = async (member: OrganizationMember) => {
    if (!id) return;

    setIsProcessing(true);

    try {
      await organizationService.addAdmin(id, { userId: member.id });
      setMembers(members.map(m =>
        m.id === member.id ? { ...m, isAdmin: true } : m
      ));
      Alert.alert('Success', `${member.firstName} is now an admin`);
    } catch (error) {
      Alert.alert('Error', getErrorMessage(error, 'Failed to promote member to admin'));
    } finally {
      setIsProcessing(false);
      setSelectedMember(null);
    }
  };

  const handleRemoveAdmin = async (member: OrganizationMember) => {
    if (!id) return;

    setIsProcessing(true);

    try {
      await organizationService.removeAdmin(id, member.id);
      setMembers(members.map(m =>
        m.id === member.id ? { ...m, isAdmin: false } : m
      ));
      Alert.alert('Success', `${member.firstName} is no longer an admin`);
    } catch (error: any) {
      const message = getErrorMessage(error, 'Failed to remove admin');
      Alert.alert('Error', message);
    } finally {
      setIsProcessing(false);
      setSelectedMember(null);
    }
  };

  const handleRemoveMember = async (member: OrganizationMember) => {
    if (!id) return;

    Alert.alert(
      'Remove Member',
      `Are you sure you want to remove ${member.firstName} ${member.lastName} from this organization?`,
      [
        { text: 'Cancel', style: 'cancel' },
        {
          text: 'Remove',
          style: 'destructive',
          onPress: async () => {
            setShowMemberDetail(false);
            setIsProcessing(true);

            try {
              await organizationService.removeMember(id, member.id);
              setMembers(members.filter(m => m.id !== member.id));
              if (organization) {
                setOrganization({
                  ...organization,
                  subscriberCount: Math.max(0, organization.subscriberCount - 1),
                });
              }
              Alert.alert('Success', `${member.firstName} has been removed`);
            } catch (error) {
              Alert.alert('Error', getErrorMessage(error, 'Failed to remove member'));
            } finally {
              setIsProcessing(false);
              setSelectedMember(null);
            }
          },
        },
      ]
    );
  };

  const handleShareInvite = async () => {
    if (!organization) return;
    await shareOrganizationInvite(organization.id, organization.name);
  };

  const handleDeleteOrganization = () => {
    if (!id || !organization) return;

    Alert.alert(
      'Delete Organization',
      `Are you sure you want to delete "${organization.name}"? This action cannot be undone. All members will be removed and upcoming events will be cancelled.`,
      [
        { text: 'Cancel', style: 'cancel' },
        {
          text: 'Delete',
          style: 'destructive',
          onPress: async () => {
            const success = await deleteOrganization(id);
            if (success) {
              Alert.alert('Organization Deleted', 'The organization has been deleted.');
              router.back();
            }
          },
        },
      ]
    );
  };

  const isAdmin = organization?.isAdmin;
  const isPrivate = !!organization?.isPrivate;
  const joinRequestStatus = organization?.myJoinRequestStatus ?? null;
  const joinRequestPending = !organization?.isSubscribed && joinRequestStatus === 'Pending';
  const joinRequestDenied = !organization?.isSubscribed && joinRequestStatus === 'Denied';
  const pendingJoinRequestCount = organization?.pendingJoinRequestCount ?? 0;

  const joinLabel = organization?.isSubscribed
    ? 'Leave Organization'
    : joinRequestPending
      ? 'Request Pending'
      : isPrivate
        ? 'Request to Join'
        : 'Join Organization';

  const joinHint = organization?.isSubscribed
    ? "You'll be notified when new events are posted"
    : joinRequestPending
      ? 'An organizer will review your request. You\'ll be notified either way.'
      : joinRequestDenied
        ? "Your request was declined, so you can't ask again. Contact an organizer if that's a mistake."
        : isPrivate
          ? 'This organization is private - an admin approves each request'
          : 'Join to get notified about new events';

  // Waiver status - ADMIN-ONLY visibility (the server also nulls the flags
  // for non-admin requesters); flags are only non-null when an active waiver exists
  const waiverActive =
    !!isAdmin &&
    members.some(
      (m) => m.hasAcceptedCurrentWaiver !== null && m.hasAcceptedCurrentWaiver !== undefined
    );
  const waiverAcceptedCount = members.filter((m) => m.hasAcceptedCurrentWaiver === true).length;
  const waiverNotAcceptedCount = members.filter((m) => m.hasAcceptedCurrentWaiver === false).length;

  return (
    <>
      <Stack.Screen
        options={{
          title: organization?.name || 'Organization',
          headerStyle: { backgroundColor: colors.bg.dark },
          headerTintColor: colors.text.primary,
          headerBackTitle: 'Back',
          headerRight: isAdmin ? () => (
            <TouchableOpacity
              onPress={() => router.push(`/organizations/edit?id=${id}`)}
              style={styles.headerButton}
            >
              <Text style={styles.headerButtonText}>Edit</Text>
            </TouchableOpacity>
          ) : undefined,
        }}
      />

      {isLoading ? (
        <View style={styles.loadingContainer}>
          <ActivityIndicator size="large" color={colors.primary.teal} />
        </View>
      ) : !organization ? (
        <View style={styles.loadingContainer}>
          <Text style={styles.errorText}>Organization not found</Text>
        </View>
      ) : (
        <>
      <ScrollView style={styles.container}>
        {/* Header */}
        <View style={styles.header}>
          <View style={styles.titleRow}>
            <Text style={styles.title}>{organization.name}</Text>
            {isAdmin && <Badge variant="purple">Admin</Badge>}
            {orgSettings?.type === 'League' && <Badge variant="teal">League</Badge>}
            {orgSettings?.type === 'Skills' && <Badge variant="teal">Skills</Badge>}
          </View>

          <SkillLevelBadges levels={organization.skillLevels} />
        </View>

        {/* Description */}
        {organization.description && (
          <View style={styles.section}>
            <Text style={styles.sectionLabel}>About</Text>
            <Text style={styles.sectionText}>{organization.description}</Text>
          </View>
        )}

        {/* Stats */}
        <View style={styles.statsSection}>
          <View style={styles.stat}>
            <Text style={styles.statValue}>{organization.subscriberCount}</Text>
            <Text style={styles.statLabel}>
              {organization.subscriberCount === 1 ? 'Member' : 'Members'}
            </Text>
          </View>
        </View>

        {/* League: the current season and the way into teams and schedule */}
        {orgSettings?.type === 'League' && (organization.isSubscribed || isAdmin) && (
          <TouchableOpacity
            style={styles.leagueCard}
            onPress={() => router.push(`/organizations/${id}/league`)}
            activeOpacity={0.7}
          >
            <View style={styles.leagueHeader}>
              <Text style={styles.sectionLabel}>League</Text>
              <Ionicons name="chevron-forward" size={18} color={colors.text.muted} />
            </View>
            {season ? (
              <>
                <Text style={styles.leagueSeason} allowFontScaling={false}>{season.name}</Text>
                <Text style={styles.leagueMeta} allowFontScaling={false}>
                  {season.lengthGames} games · starts {formatLocalDate(season.startDate, true)}
                </Text>
                <View style={styles.leagueTeams}>
                  {season.teams.map((t) => (
                    <TeamChip key={t.id} name={t.name} color={t.color} size="small" />
                  ))}
                </View>
              </>
            ) : (
              <Text style={styles.leagueMeta} allowFontScaling={false}>
                {season === null ? (isAdmin ? 'No season yet. Tap to start one.' : 'No season yet.') : 'Teams, schedule and lineups'}
              </Text>
            )}
          </TouchableOpacity>
        )}

        {/* Game results (AMP Vision): renders nothing until results are published */}
        <OrgResultsSection organizationId={organization.id} isMember={!!(organization.isSubscribed || isAdmin)} />

        {/* Members List - Visible to all subscribers */}
        {(organization.isSubscribed || isAdmin) && (
          <View style={styles.membersSection}>
            <TouchableOpacity
              style={styles.membersHeader}
              onPress={() => setShowMembers(!showMembers)}
            >
              <Text style={styles.membersTitle}>Members</Text>
              <Text style={styles.membersToggle}>{showMembers ? '▲' : '▼'}</Text>
            </TouchableOpacity>

            {showMembers && waiverActive && (
              <Text style={styles.waiverSummary} allowFontScaling={false}>
                Waiver: {waiverAcceptedCount} accepted · {waiverNotAcceptedCount} not yet accepted
              </Text>
            )}

            {showMembers && (
              <View style={styles.membersList}>
                {isLoadingMembers ? (
                  <ActivityIndicator size="small" color={colors.primary.teal} style={{ padding: 20 }} />
                ) : members.length === 0 ? (
                  <Text style={styles.noMembers}>No members yet</Text>
                ) : (
                  members.map((member) => {
                    const isCurrentUser = member.id === user?.id;
                    return (
                      <TouchableOpacity
                        key={member.id}
                        style={styles.memberCard}
                        onPress={() => handleMemberPress(member)}
                        activeOpacity={0.7}
                      >
                        <View style={styles.memberAvatar}>
                          <Text style={styles.memberAvatarText}>
                            {member.firstName.charAt(0)}{member.lastName.charAt(0)}
                          </Text>
                        </View>
                        <View style={styles.memberInfo}>
                          <View style={styles.memberNameRow}>
                            <Text style={styles.memberName}>
                              {member.firstName} {member.lastName}
                            </Text>
                            {member.isAdmin && <Badge variant="purple">Admin</Badge>}
                            {waiverActive && member.hasAcceptedCurrentWaiver === true && (
                              <Badge variant="green">Waiver ✓</Badge>
                            )}
                            {waiverActive && member.hasAcceptedCurrentWaiver === false && (
                              <Badge variant="warning">No waiver</Badge>
                            )}
                            {isCurrentUser && <Text style={styles.youLabel}>(You)</Text>}
                          </View>
                          {/* Show email for admins, badges for everyone */}
                          {isAdmin && member.email ? (
                            <Text style={styles.memberEmail}>{member.email}</Text>
                          ) : (
                            member.badges && member.badges.length > 0 && (
                              <BadgeIconsRow
                                badges={member.badges}
                                size={20}
                                maxDisplay={3}
                                ownerName={`${member.firstName} ${member.lastName}`.trim()}
                              />
                            )
                          )}
                        </View>
                      </TouchableOpacity>
                    );
                  })
                )}
              </View>
            )}
          </View>
        )}

        {/* Subscribe Button */}
        {user && !isAdmin && (
          <TouchableOpacity
            style={[
              styles.subscribeButton,
              organization.isSubscribed && styles.subscribedButton,
              (isProcessing || joinRequestPending) && styles.disabledButton,
            ]}
            onPress={handleSubscriptionToggle}
            disabled={isProcessing || joinRequestPending}
          >
            {isProcessing ? (
              <ActivityIndicator color={organization.isSubscribed ? colors.primary.teal : colors.bg.darkest} />
            ) : (
              <Text style={[
                styles.subscribeButtonText,
                organization.isSubscribed && styles.leaveButtonText,
              ]} allowFontScaling={false}>
                {joinLabel}
              </Text>
            )}
          </TouchableOpacity>
        )}

        {!isAdmin && (
          <Text style={styles.hint} allowFontScaling={false}>
            {joinHint}
          </Text>
        )}

        {/* Event Defaults Button - visible to admins only */}
        {isAdmin && (
          <TouchableOpacity
            style={styles.settingsButton}
            onPress={() => router.push(`/organizations/${id}/settings`)}
          >
            <Ionicons name="settings-outline" size={20} color={colors.text.secondary} />
            <Text style={styles.settingsButtonText}>Settings & Event Defaults</Text>
          </TouchableOpacity>
        )}

        {/* Legal Waiver Button - visible to admins only */}
        {isAdmin && (
          <TouchableOpacity
            style={styles.settingsButton}
            onPress={() => router.push(`/organizations/${id}/waiver`)}
          >
            <Ionicons name="document-text-outline" size={20} color={colors.text.secondary} />
            <Text style={styles.settingsButtonText}>Legal Waiver</Text>
          </TouchableOpacity>
        )}

        {/* Join Requests Button - admins of private orgs only */}
        {isAdmin && isPrivate && (
          <TouchableOpacity
            style={styles.settingsButton}
            onPress={() => router.push(`/organizations/${id}/join-requests`)}
          >
            <Ionicons name="person-add-outline" size={20} color={colors.text.secondary} />
            <Text style={styles.settingsButtonText} allowFontScaling={false}>
              Join Requests{pendingJoinRequestCount > 0 ? ` (${pendingJoinRequestCount})` : ''}
            </Text>
          </TouchableOpacity>
        )}

        {/* Auto-Roster Button - visible to admins only */}
        {isAdmin && (
          <TouchableOpacity
            style={styles.settingsButton}
            onPress={() => router.push(`/organizations/${id}/auto-roster`)}
          >
            <Ionicons name="people-outline" size={20} color={colors.text.secondary} />
            <Text style={styles.settingsButtonText}>Auto-Roster</Text>
          </TouchableOpacity>
        )}

        {/* Share Invite Button - visible to all members */}
        {(organization.isSubscribed || isAdmin) && (
          <TouchableOpacity
            style={styles.shareButton}
            onPress={handleShareInvite}
          >
            <Text style={styles.shareButtonText}>Share Invite</Text>
          </TouchableOpacity>
        )}

        {/* Delete Organization Button - visible to admins only */}
        {isAdmin && (
          <TouchableOpacity
            style={styles.deleteOrgButton}
            onPress={handleDeleteOrganization}
          >
            <Text style={styles.deleteOrgButtonText}>Delete Organization</Text>
          </TouchableOpacity>
        )}

        <View style={{ height: 40 }} />
      </ScrollView>

      {/* Member Detail Modal */}
      <MemberDetailModal
        visible={showMemberDetail}
        member={selectedMember}
        isAdmin={isAdmin}
        isCurrentUser={selectedMember?.id === user?.id}
        onClose={() => {
          setShowMemberDetail(false);
          setSelectedMember(null);
        }}
        onPromoteToAdmin={isAdmin ? handlePromoteToAdmin : undefined}
        onRemoveAdmin={isAdmin ? handleRemoveAdmin : undefined}
        onRemoveMember={isAdmin ? handleRemoveMember : undefined}
      />
        </>
      )}
    </>
  );
}

const styles = StyleSheet.create({
  container: {
    flex: 1,
    backgroundColor: colors.bg.darkest,
  },
  loadingContainer: {
    flex: 1,
    justifyContent: 'center',
    alignItems: 'center',
    backgroundColor: colors.bg.darkest,
  },
  errorText: {
    color: colors.text.muted,
    fontSize: 16,
  },
  header: {
    backgroundColor: colors.bg.dark,
    padding: spacing.lg,
    borderBottomWidth: 1,
    borderBottomColor: colors.border.default,
  },
  titleRow: {
    flexDirection: 'row',
    alignItems: 'center',
    gap: spacing.sm,
    marginBottom: spacing.sm,
  },
  title: {
    fontSize: 24,
    fontWeight: '700',
    color: colors.text.primary,
  },
  skillBadge: {
    alignSelf: 'flex-start',
    paddingHorizontal: spacing.sm,
    paddingVertical: spacing.xs,
    borderRadius: radius.round,
  },
  skillText: {
    fontSize: 13,
    fontWeight: '600',
    color: colors.bg.darkest,
  },
  section: {
    backgroundColor: colors.bg.dark,
    padding: spacing.md,
    marginTop: spacing.sm,
  },
  sectionLabel: {
    fontSize: 13,
    fontWeight: '600',
    color: colors.text.muted,
    textTransform: 'uppercase',
    letterSpacing: 0.5,
    marginBottom: spacing.sm,
  },
  sectionText: {
    fontSize: 16,
    color: colors.text.secondary,
    lineHeight: 24,
  },
  statsSection: {
    flexDirection: 'row',
    backgroundColor: colors.bg.dark,
    padding: spacing.md,
    marginTop: spacing.sm,
  },
  stat: {
    alignItems: 'center',
    marginRight: spacing.xl,
  },
  statValue: {
    fontSize: 28,
    fontWeight: '700',
    color: colors.primary.teal,
  },
  statLabel: {
    fontSize: 14,
    color: colors.text.muted,
    marginTop: spacing.xs,
  },
  leagueCard: {
    backgroundColor: colors.bg.dark,
    padding: spacing.md,
    marginTop: spacing.sm,
  },
  leagueHeader: {
    flexDirection: 'row',
    justifyContent: 'space-between',
    alignItems: 'center',
  },
  leagueSeason: {
    fontSize: 18,
    fontWeight: '700',
    color: colors.text.primary,
  },
  leagueMeta: {
    fontSize: 14,
    color: colors.text.muted,
    marginTop: spacing.xs,
  },
  leagueTeams: {
    flexDirection: 'row',
    flexWrap: 'wrap',
    gap: spacing.sm,
    marginTop: spacing.sm,
  },
  membersSection: {
    backgroundColor: colors.bg.dark,
    marginTop: spacing.sm,
  },
  membersHeader: {
    flexDirection: 'row',
    justifyContent: 'space-between',
    alignItems: 'center',
    padding: spacing.md,
  },
  membersTitle: {
    fontSize: 16,
    fontWeight: '600',
    color: colors.text.primary,
  },
  membersToggle: {
    fontSize: 14,
    color: colors.text.muted,
  },
  membersList: {
    paddingHorizontal: spacing.md,
    paddingBottom: spacing.md,
  },
  waiverSummary: {
    fontSize: 13,
    color: colors.text.muted,
    paddingHorizontal: spacing.md,
    paddingBottom: spacing.sm,
  },
  noMembers: {
    color: colors.text.muted,
    fontStyle: 'italic',
  },
  memberCard: {
    flexDirection: 'row',
    alignItems: 'center',
    paddingVertical: spacing.sm,
    borderBottomWidth: 1,
    borderBottomColor: colors.border.default,
  },
  memberAvatar: {
    width: 40,
    height: 40,
    borderRadius: 20,
    backgroundColor: colors.bg.active,
    alignItems: 'center',
    justifyContent: 'center',
    marginRight: spacing.md,
  },
  memberAvatarText: {
    fontSize: 14,
    fontWeight: '700',
    color: colors.text.muted,
  },
  memberInfo: {
    flex: 1,
  },
  memberNameRow: {
    flexDirection: 'row',
    alignItems: 'center',
    flexWrap: 'wrap',
    gap: spacing.sm,
  },
  memberName: {
    fontSize: 15,
    fontWeight: '500',
    color: colors.text.primary,
  },
  youLabel: {
    fontSize: 13,
    color: colors.text.muted,
    fontStyle: 'italic',
  },
  memberEmail: {
    fontSize: 13,
    color: colors.text.muted,
    marginTop: 2,
  },
  subscribeButton: {
    backgroundColor: colors.primary.teal,
    marginHorizontal: spacing.lg,
    marginTop: spacing.lg,
    paddingVertical: spacing.md,
    borderRadius: radius.md,
    alignItems: 'center',
  },
  subscribedButton: {
    backgroundColor: colors.subtle.teal,
    borderWidth: 1,
    borderColor: colors.primary.teal,
  },
  disabledButton: {
    opacity: 0.7,
  },
  subscribeButtonText: {
    color: colors.bg.darkest,
    fontSize: 18,
    fontWeight: '600',
  },
  subscribedButtonText: {
    color: colors.primary.teal,
  },
  leaveButtonText: {
    color: colors.status.error,
  },
  hint: {
    textAlign: 'center',
    color: colors.text.muted,
    fontSize: 14,
    marginTop: spacing.sm,
    marginBottom: spacing.xl,
    paddingHorizontal: spacing.lg,
  },
  settingsButton: {
    backgroundColor: colors.bg.hover,
    marginHorizontal: spacing.lg,
    marginTop: spacing.md,
    paddingVertical: spacing.md,
    borderRadius: radius.md,
    alignItems: 'center',
    flexDirection: 'row',
    justifyContent: 'center',
    gap: spacing.sm,
    borderWidth: 1,
    borderColor: colors.border.default,
  },
  settingsButtonText: {
    color: colors.text.secondary,
    fontSize: 16,
    fontWeight: '600',
  },
  shareButton: {
    backgroundColor: colors.bg.hover,
    marginHorizontal: spacing.lg,
    marginTop: spacing.md,
    paddingVertical: spacing.md,
    borderRadius: radius.md,
    alignItems: 'center',
    borderWidth: 1,
    borderColor: colors.border.default,
  },
  shareButtonText: {
    color: colors.text.secondary,
    fontSize: 16,
    fontWeight: '600',
  },
  deleteOrgButton: {
    backgroundColor: 'transparent',
    marginHorizontal: spacing.lg,
    marginTop: spacing.md,
    paddingVertical: spacing.md,
    borderRadius: radius.md,
    alignItems: 'center',
    borderWidth: 1,
    borderColor: colors.status.error,
  },
  deleteOrgButtonText: {
    color: colors.status.error,
    fontSize: 16,
    fontWeight: '600',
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
