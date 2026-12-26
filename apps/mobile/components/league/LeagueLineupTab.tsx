import { useCallback, useEffect, useMemo, useState } from 'react';
import { View, Text, ScrollView, TouchableOpacity, Alert, ActivityIndicator, RefreshControl, StyleSheet } from 'react-native';
import { Ionicons } from '@expo/vector-icons';
import type { LeagueLineupDto, LeagueLineupSideDto, LeaguePersonDto, LeagueSeasonDto, LeagueSubRequestDto } from '@bhmhockey/shared';
import { useLeagueStore } from '../../stores/leagueStore';
import { useAuthStore } from '../../stores/authStore';
import { Badge } from '../Badge';
import { colors, spacing, radius } from '../../theme';
import { fullName } from '../../utils/league';
import { TeamChip } from './TeamChip';
import { LineupEditorModal } from './LineupEditorModal';
import { AddSubModal } from './AddSubModal';

interface LeagueLineupTabProps {
  eventId: string;
  /** The game is over: lineups are shown, not changed (the server refuses changes too). */
  hasEnded: boolean;
}

/**
 * A league game's two lineups in team colors. The team's captain or alternate
 * (or the commissioner) sets the lineup and adds subs; the other team's
 * captains approve or decline a skater sub.
 */
export function LeagueLineupTab({ eventId, hasEnded }: LeagueLineupTabProps) {
  const userId = useAuthStore((st) => st.user?.id);
  const lineup = useLeagueStore((st) => st.lineups[eventId]);
  const season = useLeagueStore((st) => (lineup ? st.seasons[lineup.seasonId] : undefined));
  const store = useLeagueStore.getState();
  const [loading, setLoading] = useState(!lineup);
  const [refreshing, setRefreshing] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [editingTeamId, setEditingTeamId] = useState<string | null>(null);
  const [subForTeamId, setSubForTeamId] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const load = useCallback(async () => {
    const l = await store.fetchLineup(eventId);
    if (!l) { setError(useLeagueStore.getState().error ?? 'Failed to load the lineups'); return; }
    setError(null);
    await store.fetchSeason(l.seasonId);
  }, [eventId]);

  useEffect(() => { load().finally(() => setLoading(false)); }, [load]);

  const refresh = async () => {
    setRefreshing(true);
    try { await load(); } finally { setRefreshing(false); }
  };

  const run = async (call: () => Promise<unknown>) => {
    setBusy(true);
    try {
      const done = await call();
      if (!done) Alert.alert('Error', useLeagueStore.getState().error ?? 'Something went wrong');
      return !!done;
    } finally { setBusy(false); }
  };

  const inGame = useMemo(() => {
    const ids = new Set<string>();
    if (!lineup) return ids;
    for (const side of [lineup.team1, lineup.team2]) {
      side.players.forEach((p) => ids.add(p.userId));
      side.pendingSubs.forEach((p) => ids.add(p.userId));
    }
    // the two playing teams' own players are put in by their captains, not as subs
    season?.teams.filter((t) => t.id === lineup.team1.team.id || t.id === lineup.team2.team.id)
      .forEach((t) => t.members.forEach((m) => ids.add(m.userId)));
    return ids;
  }, [lineup, season]);

  if (loading) {
    return <View style={styles.centered}><ActivityIndicator color={colors.primary.teal} /></View>;
  }
  if (!lineup) {
    return <View style={styles.centered}><Text style={styles.muted}>{error ?? 'No lineups'}</Text></View>;
  }

  const cancelled = lineup.status === 'Cancelled';
  const archived = season?.status === 'Archived';
  const open = !hasEnded && !cancelled && !archived;
  const editingSide = editingTeamId ? sideOf(lineup, editingTeamId) : null;
  const editingTeam = season?.teams.find((t) => t.id === editingTeamId);
  const subSide = subForTeamId ? sideOf(lineup, subForTeamId) : null;
  const subTeam = season?.teams.find((t) => t.id === subForTeamId);
  const otherOf = (teamId: string) => (lineup.team1.team.id === teamId ? lineup.team2 : lineup.team1);
  const byeTeams = season?.teams.filter((t) => lineup.bye.some((b) => b.id === t.id)) ?? [];

  const pickSub = (person: LeaguePersonDto, position: 'Skater' | 'Goalie') => {
    if (!subForTeamId || !subTeam) return;
    const other = otherOf(subForTeamId).team.name;
    const message = position === 'Goalie'
      ? `${fullName(person)} goes straight into ${subTeam.name}'s lineup and is told.`
      : `${other}'s captain is asked to approve ${fullName(person)}. They are told once approved.`;
    Alert.alert(position === 'Goalie' ? 'Add Goalie Sub' : 'Ask for Skater Sub', message, [
      { text: 'Cancel', style: 'cancel' },
      {
        text: position === 'Goalie' ? 'Add' : 'Ask',
        onPress: async () => {
          const teamId = subForTeamId;
          setSubForTeamId(null);
          await run(() => store.addSub(eventId, teamId, person.userId, position));
        },
      },
    ]);
  };

  return (
    <ScrollView
      style={styles.container}
      contentContainerStyle={styles.content}
      refreshControl={<RefreshControl refreshing={refreshing} onRefresh={refresh} tintColor={colors.primary.teal} />}
    >
      <View style={styles.matchup}>
        <TeamChip name={lineup.team1.team.name} color={lineup.team1.team.color} />
        <Text style={styles.vs} allowFontScaling={false}>vs</Text>
        <TeamChip name={lineup.team2.team.name} color={lineup.team2.team.color} />
        {busy && <ActivityIndicator color={colors.primary.teal} style={{ marginLeft: spacing.sm }} />}
      </View>
      {lineup.bye.length > 0 && (
        <Text style={[styles.muted, styles.center]} allowFontScaling={false}>Bye: {lineup.bye.map((b) => b.name).join(', ')}</Text>
      )}
      {cancelled && <View style={styles.banner}><Text style={styles.bannerText} allowFontScaling={false}>This game is cancelled.</Text></View>}
      {archived && <View style={styles.banner}><Text style={styles.bannerText} allowFontScaling={false}>This season is archived.</Text></View>}

      {[lineup.team1, lineup.team2].map((side) => (
        <SideCard
          key={side.team.id}
          side={side}
          open={open}
          userId={userId}
          onSetLineup={() => setEditingTeamId(side.team.id)}
          onAddSub={() => setSubForTeamId(side.team.id)}
          onRemove={(p) => Alert.alert('Take Out', `Take ${fullName(p)} out of ${side.team.name}'s lineup?`, [
            { text: 'Cancel', style: 'cancel' },
            { text: 'Take Out', style: 'destructive', onPress: () => run(() => store.removeLineupPlayer(eventId, side.team.id, p.userId)) },
          ])}
          onApprove={(sub) => run(() => store.approveSub(eventId, sub.id))}
          onDecline={(sub) => Alert.alert('Decline Sub', `Decline ${fullName(sub)} for ${side.team.name}?`, [
            { text: 'Cancel', style: 'cancel' },
            { text: 'Decline', style: 'destructive', onPress: () => run(() => store.declineSub(eventId, sub.id)) },
          ])}
          onWithdraw={(sub) => run(() => store.withdrawSub(eventId, sub.id))}
          approverOf={otherOf(side.team.id)}
        />
      ))}

      {editingSide && editingTeam && (
        <LineupEditorModal
          visible
          team={editingTeam}
          current={editingSide.players}
          onClose={() => setEditingTeamId(null)}
          onSave={(players) => run(() => store.setLineup(eventId, editingTeam.id, players))}
        />
      )}
      {subSide && subTeam && (
        <AddSubModal
          visible
          eventId={eventId}
          team={subTeam}
          otherTeamName={otherOf(subTeam.id).team.name}
          byeTeams={byeTeams}
          excludedIds={inGame}
          onPick={pickSub}
          onClose={() => setSubForTeamId(null)}
        />
      )}
    </ScrollView>
  );
}

function sideOf(lineup: LeagueLineupDto, teamId: string): LeagueLineupSideDto | null {
  return lineup.team1.team.id === teamId ? lineup.team1 : lineup.team2.team.id === teamId ? lineup.team2 : null;
}

function SideCard({ side, open, userId, onSetLineup, onAddSub, onRemove, onApprove, onDecline, onWithdraw, approverOf }: {
  side: LeagueLineupSideDto;
  open: boolean;
  userId?: string;
  onSetLineup: () => void;
  onAddSub: () => void;
  onRemove: (p: LeaguePersonDto) => void;
  onApprove: (s: LeagueSubRequestDto) => void;
  onDecline: (s: LeagueSubRequestDto) => void;
  onWithdraw: (s: LeagueSubRequestDto) => void;
  approverOf: LeagueLineupSideDto;
}) {
  const goalies = side.players.filter((p) => p.position === 'Goalie');
  const skaters = side.players.filter((p) => p.position !== 'Goalie');
  const canEdit = open && side.canEdit;
  // The flag is on the side whose subs the caller decides (the other team's captains, or the commissioner)
  const canDecide = open && side.canApproveSubs;

  return (
    <View style={[styles.card, { borderTopColor: side.team.color }]}>
      <View style={styles.cardHeader}>
        <TeamChip name={side.team.name} color={side.team.color} />
        <Text style={styles.muted} allowFontScaling={false}>{side.players.length} playing</Text>
      </View>

      {side.players.length === 0 && (
        <Text style={[styles.muted, { marginVertical: spacing.sm }]} allowFontScaling={false}>
          {canEdit ? 'No lineup yet. Set it from the team.' : "The captain hasn't set the lineup yet."}
        </Text>
      )}
      {[...goalies, ...skaters].map((p) => (
        <View key={p.userId} style={styles.playerRow}>
          <Text style={[styles.pos, p.position === 'Goalie' && styles.posGoalie]} allowFontScaling={false}>
            {p.position === 'Goalie' ? 'G' : ''}
          </Text>
          <Text style={styles.player} allowFontScaling={false} numberOfLines={1}>
            {fullName(p)}{p.userId === userId ? ' (You)' : ''}
          </Text>
          {p.isSub && <Badge variant="purple">{p.subFromTeam ? `Sub · ${p.subFromTeam}` : 'Sub'}</Badge>}
          {canEdit && (
            <TouchableOpacity onPress={() => onRemove(p)} hitSlop={{ top: 8, bottom: 8, left: 8, right: 8 }}>
              <Ionicons name="close-circle-outline" size={20} color={colors.text.muted} />
            </TouchableOpacity>
          )}
        </View>
      ))}

      {side.pendingSubs.length > 0 && (
        <View style={styles.pending}>
          <Text style={styles.pendingTitle} allowFontScaling={false}>Waiting for {approverOf.team.name}'s captain</Text>
          {side.pendingSubs.map((sub) => (
            <View key={sub.id} style={{ marginTop: spacing.sm }}>
              <Text style={styles.player} allowFontScaling={false}>
                {fullName(sub)}{sub.fromTeam ? ` (${sub.fromTeam})` : ''}
              </Text>
              <Text style={styles.muted} allowFontScaling={false}>Asked by {fullName(sub.requestedBy)}</Text>
              <View style={[styles.actions]}>
                {canDecide && (
                  <>
                    <TouchableOpacity style={[styles.smallButton, styles.approve]} onPress={() => onApprove(sub)}>
                      <Text style={styles.approveText} allowFontScaling={false}>Approve</Text>
                    </TouchableOpacity>
                    <TouchableOpacity style={styles.smallButton} onPress={() => onDecline(sub)}>
                      <Text style={styles.smallButtonText} allowFontScaling={false}>Decline</Text>
                    </TouchableOpacity>
                  </>
                )}
                {canEdit && !canDecide && (
                  <TouchableOpacity style={styles.smallButton} onPress={() => onWithdraw(sub)}>
                    <Text style={styles.smallButtonText} allowFontScaling={false}>Withdraw</Text>
                  </TouchableOpacity>
                )}
              </View>
            </View>
          ))}
        </View>
      )}

      {canEdit && (
        <View style={styles.actions}>
          <TouchableOpacity style={[styles.smallButton, styles.primary]} onPress={onSetLineup}>
            <Text style={styles.primaryText} allowFontScaling={false}>Set Lineup</Text>
          </TouchableOpacity>
          <TouchableOpacity style={styles.smallButton} onPress={onAddSub}>
            <Text style={styles.smallButtonText} allowFontScaling={false}>Add Sub</Text>
          </TouchableOpacity>
        </View>
      )}
    </View>
  );
}

const styles = StyleSheet.create({
  container: { flex: 1, backgroundColor: colors.bg.darkest },
  content: { padding: spacing.md, paddingBottom: spacing.xxl },
  centered: { flex: 1, alignItems: 'center', justifyContent: 'center', padding: spacing.lg },
  matchup: { flexDirection: 'row', alignItems: 'center', justifyContent: 'center', gap: spacing.sm, marginBottom: spacing.xs },
  vs: { color: colors.text.muted, fontWeight: '600' },
  center: { textAlign: 'center' },
  muted: { fontSize: 13, color: colors.text.muted },
  banner: { backgroundColor: colors.status.warningSubtle, borderRadius: radius.md, padding: spacing.sm, marginTop: spacing.sm },
  bannerText: { color: colors.status.warning, textAlign: 'center', fontWeight: '600' },
  card: {
    backgroundColor: colors.bg.dark, borderRadius: radius.lg, borderWidth: 1, borderColor: colors.border.default,
    borderTopWidth: 4, padding: spacing.md, marginTop: spacing.md,
  },
  cardHeader: { flexDirection: 'row', justifyContent: 'space-between', alignItems: 'center', marginBottom: spacing.sm },
  playerRow: {
    flexDirection: 'row', alignItems: 'center', gap: spacing.sm, paddingVertical: 6,
    borderTopWidth: 1, borderTopColor: colors.border.default,
  },
  pos: { width: 18, color: colors.text.muted, fontWeight: '700', fontSize: 13 },
  posGoalie: { color: colors.primary.purple },
  player: { flex: 1, fontSize: 15, color: colors.text.primary },
  pending: {
    marginTop: spacing.md, padding: spacing.sm, borderRadius: radius.md,
    backgroundColor: colors.status.warningSubtle,
  },
  pendingTitle: { color: colors.status.warning, fontWeight: '600', fontSize: 13 },
  actions: { flexDirection: 'row', gap: spacing.sm, marginTop: spacing.sm },
  smallButton: {
    paddingHorizontal: spacing.md, paddingVertical: spacing.sm, borderRadius: radius.md,
    borderWidth: 1, borderColor: colors.border.muted, backgroundColor: colors.bg.hover,
  },
  smallButtonText: { color: colors.text.secondary, fontWeight: '600' },
  primary: { backgroundColor: colors.primary.teal, borderColor: colors.primary.teal },
  primaryText: { color: colors.bg.darkest, fontWeight: '700' },
  approve: { backgroundColor: colors.primary.green, borderColor: colors.primary.green },
  approveText: { color: colors.bg.darkest, fontWeight: '700' },
});
