import { useCallback, useState } from 'react';
import { View, Text, ScrollView, TouchableOpacity, ActivityIndicator, Alert, RefreshControl } from 'react-native';
import { useLocalSearchParams, useRouter, useFocusEffect } from 'expo-router';
import { Ionicons } from '@expo/vector-icons';
import { organizationService } from '@bhmhockey/api-client';
import { useLeagueStore } from '../../../../stores/leagueStore';
import { useAuthStore } from '../../../../stores/authStore';
import { Badge } from '../../../../components';
import { TeamChip, TeamFormModal, leagueStyles as s } from '../../../../components/league';
import { colors, spacing } from '../../../../theme';
import { formatLocalDate, fullName, gamesLeftMessage, remainingGames } from '../../../../utils/league';
import type { LeagueTeamDto } from '@bhmhockey/shared';

/** The league's current season: its teams and, for the commissioner, everything to run it. */
export default function LeagueScreen() {
  const { id } = useLocalSearchParams<{ id: string }>();
  const router = useRouter();
  const userId = useAuthStore((st) => st.user?.id);
  const season = useLeagueStore((st) => (id ? st.currentSeason[id] : undefined));
  const settings = useLeagueStore((st) => (id ? st.settings[id] : undefined));
  // The server lists past seasons only to the commissioner and the captains
  const pastCount = useLeagueStore((st) => (id ? (st.seasonList[id] ?? []).filter((x) => x.status === 'Archived').length : 0));
  const fetchCurrentSeason = useLeagueStore((st) => st.fetchCurrentSeason);
  const fetchSettings = useLeagueStore((st) => st.fetchSettings);
  const createTeam = useLeagueStore((st) => st.createTeam);
  const archiveSeason = useLeagueStore((st) => st.archiveSeason);
  const [loading, setLoading] = useState(season === undefined);
  const [refreshing, setRefreshing] = useState(false);
  const [addingTeam, setAddingTeam] = useState(false);
  const [isAdmin, setIsAdmin] = useState(false);

  const load = useCallback(async () => {
    if (!id) return;
    const [, , org] = await Promise.all([
      fetchCurrentSeason(id),
      fetchSettings(id),
      organizationService.getById(id).catch(() => null),
    ]);
    useLeagueStore.getState().fetchSeasons(id);
    if (org) setIsAdmin(!!org.isAdmin);
    const err = useLeagueStore.getState().error;
    if (err) Alert.alert('Error', err);
  }, [id, fetchCurrentSeason, fetchSettings]);

  useFocusEffect(
    useCallback(() => {
      load().finally(() => setLoading(false));
    }, [load])
  );

  const refresh = async () => {
    setRefreshing(true);
    try { await load(); } finally { setRefreshing(false); }
  };

  /** A season ends only with no games left: each remaining game is cancelled on the schedule, one at a time. */
  const gamesLeft = async (): Promise<boolean> => {
    if (!season) return false;
    const games = await useLeagueStore.getState().fetchGames(season.id);
    const left = games ? remainingGames(games) : 0;
    if (left === 0) return false;
    Alert.alert('Games Left to Play', gamesLeftMessage(season.name, left), [
      { text: 'Not Now', style: 'cancel' },
      { text: 'Open Schedule', onPress: () => router.push(`/organizations/${id}/league/schedule`) },
    ]);
    return true;
  };

  const onStartNext = async () => {
    if (await gamesLeft()) return;
    router.push(`/organizations/${id}/league/season`);
  };

  const onArchive = async () => {
    if (!season) return;
    if (await gamesLeft()) return;
    Alert.alert(
      'Archive Season',
      `End ${season.name} without starting a new one? It becomes read-only. To roll teams over into a new season, use "Start Next Season" instead.`,
      [
        { text: 'Cancel', style: 'cancel' },
        {
          text: 'Archive',
          style: 'destructive',
          onPress: async () => {
            const done = await archiveSeason(season.id);
            if (!done) Alert.alert('Error', useLeagueStore.getState().error ?? 'Failed to archive the season');
          },
        },
      ]
    );
  };

  if (loading) {
    return <View style={s.centered}><ActivityIndicator size="large" color={colors.primary.teal} /></View>;
  }

  if (!season) {
    return (
      <ScrollView style={s.screen} contentContainerStyle={s.content}>
        <View style={s.card}>
          <Text style={s.title} allowFontScaling={false}>No current season</Text>
          <Text style={[s.body, { marginTop: spacing.sm }]} allowFontScaling={false}>
            The league has no season going. Once the commissioner starts one, its teams and schedule show here.
          </Text>
          {settings && settings.type !== 'League' && (
            <Text style={[s.muted, { marginTop: spacing.sm }]} allowFontScaling={false}>
              This organization is set up as {settings.type}. Change its type to League in Settings to run seasons.
            </Text>
          )}
        </View>
        {isAdmin && settings?.type === 'League' && <StartSeasonButton orgId={id!} />}
        {pastCount > 0 && <PastSeasonsButton orgId={id!} count={pastCount} />}
      </ScrollView>
    );
  }

  const manage = season.canManage;
  const myTeam = season.teams.find((t) => t.id === season.myTeamId);

  return (
    <ScrollView
      style={s.screen}
      contentContainerStyle={s.content}
      refreshControl={<RefreshControl refreshing={refreshing} onRefresh={refresh} tintColor={colors.primary.teal} />}
    >
      {/* Season */}
      <View style={s.card}>
        <View style={[s.row, { justifyContent: 'space-between' }]}>
          <Text style={[s.title, { flex: 1 }]} allowFontScaling={false}>{season.name}</Text>
          {manage && <Badge variant="purple">Commissioner</Badge>}
        </View>
        <Text style={[s.muted, { marginTop: spacing.xs }]} allowFontScaling={false}>
          {season.lengthGames} games · starts {formatLocalDate(season.startDate, true)}
        </Text>
        {myTeam && (
          <View style={[s.row, { marginTop: spacing.sm }]}>
            <Text style={s.body} allowFontScaling={false}>Your team:</Text>
            <TeamChip name={myTeam.name} color={myTeam.color} size="small" />
          </View>
        )}
        <TouchableOpacity style={s.secondaryButton} onPress={() => router.push(`/organizations/${id}/league/schedule`)}>
          <Ionicons name="calendar-outline" size={20} color={colors.text.secondary} />
          <Text style={s.secondaryButtonText} allowFontScaling={false}>Schedule</Text>
        </TouchableOpacity>
      </View>

      {/* Teams */}
      <Text style={s.sectionLabel} allowFontScaling={false}>Teams</Text>
      {season.teams.length === 0 && (
        <Text style={[s.muted, { marginBottom: spacing.md }]} allowFontScaling={false}>
          {manage ? 'No teams yet. Add the season\'s teams, then their players.' : 'No teams yet.'}
        </Text>
      )}
      {season.teams.map((team) => (
        <TeamRow
          key={team.id}
          team={team}
          mine={team.id === season.myTeamId}
          showPaid={manage}
          onPress={() => router.push(`/organizations/${id}/league/team/${team.id}`)}
          userId={userId}
        />
      ))}

      {pastCount > 0 && <PastSeasonsButton orgId={id!} count={pastCount} />}

      {manage && (
        <>
          <TouchableOpacity style={s.secondaryButton} onPress={() => setAddingTeam(true)}>
            <Ionicons name="add" size={20} color={colors.text.secondary} />
            <Text style={s.secondaryButtonText} allowFontScaling={false}>Add Team</Text>
          </TouchableOpacity>

          <Text style={[s.sectionLabel, { marginTop: spacing.lg }]} allowFontScaling={false}>Season</Text>
          <TouchableOpacity style={s.secondaryButton} onPress={() => router.push(`/organizations/${id}/league/season?seasonId=${season.id}`)}>
            <Ionicons name="create-outline" size={20} color={colors.text.secondary} />
            <Text style={s.secondaryButtonText} allowFontScaling={false}>Edit Season</Text>
          </TouchableOpacity>
          <TouchableOpacity style={s.secondaryButton} onPress={onStartNext}>
            <Ionicons name="play-forward-outline" size={20} color={colors.text.secondary} />
            <Text style={s.secondaryButtonText} allowFontScaling={false}>Start Next Season</Text>
          </TouchableOpacity>
          <TouchableOpacity style={s.dangerButton} onPress={onArchive}>
            <Text style={s.dangerButtonText} allowFontScaling={false}>Archive Season</Text>
          </TouchableOpacity>
        </>
      )}

      <TeamFormModal
        visible={addingTeam}
        title="Add Team"
        saveLabel="Add Team"
        onClose={() => setAddingTeam(false)}
        onSave={async (name, color) => {
          const done = await createTeam(season.id, name, color);
          if (!done) Alert.alert('Error', useLeagueStore.getState().error ?? 'Failed to add the team');
          return !!done;
        }}
      />
    </ScrollView>
  );
}

function TeamRow({ team, mine, showPaid, onPress, userId }: {
  team: LeagueTeamDto; mine: boolean; showPaid: boolean; onPress: () => void; userId?: string;
}) {
  const paid = team.members.filter((m) => m.seasonPaid === true).length;
  const amCaptain = team.captain?.userId === userId || team.alternateCaptain?.userId === userId;
  return (
    <TouchableOpacity style={[s.card, { borderLeftWidth: 4, borderLeftColor: team.color }]} onPress={onPress} activeOpacity={0.7}>
      <View style={[s.row, { justifyContent: 'space-between' }]}>
        <View style={[s.row, { flex: 1, flexWrap: 'wrap' }]}>
          <TeamChip name={team.name} color={team.color} />
          {mine && <Badge variant="green">Your team</Badge>}
          {amCaptain && <Badge variant="teal">Captain</Badge>}
        </View>
        <Ionicons name="chevron-forward" size={18} color={colors.text.muted} />
      </View>
      <Text style={[s.muted, { marginTop: spacing.sm }]} allowFontScaling={false}>
        C: {team.captain ? fullName(team.captain) : 'not set'}
        {'   '}A: {team.alternateCaptain ? fullName(team.alternateCaptain) : 'not set'}
      </Text>
      <Text style={[s.muted, { marginTop: 2 }]} allowFontScaling={false}>
        {team.members.length} {team.members.length === 1 ? 'player' : 'players'}
        {showPaid ? ` · ${paid}/${team.members.length} paid for the season` : ''}
      </Text>
    </TouchableOpacity>
  );
}

/** "Start a Season", for the commissioner of a league with none. */
function StartSeasonButton({ orgId }: { orgId: string }) {
  const router = useRouter();
  return (
    <TouchableOpacity style={s.primaryButton} onPress={() => router.push(`/organizations/${orgId}/league/season`)}>
      <Text style={s.primaryButtonText} allowFontScaling={false}>Start a Season</Text>
    </TouchableOpacity>
  );
}

/** Past seasons: shown only when the server lists some (the commissioner and the captains). */
function PastSeasonsButton({ orgId, count }: { orgId: string; count: number }) {
  const router = useRouter();
  return (
    <TouchableOpacity style={s.secondaryButton} onPress={() => router.push(`/organizations/${orgId}/league/past`)}>
      <Ionicons name="archive-outline" size={20} color={colors.text.secondary} />
      <Text style={s.secondaryButtonText} allowFontScaling={false}>Past Seasons ({count})</Text>
    </TouchableOpacity>
  );
}

/** A failure while drawing this screen shows an error with Try Again, not a blank screen. */
export { LeagueErrorBoundary as ErrorBoundary } from '../../../../components/league';
