import { useCallback, useLayoutEffect, useState } from 'react';
import { View, Text, ScrollView, TouchableOpacity, ActivityIndicator } from 'react-native';
import { useLocalSearchParams, useRouter, useNavigation, useFocusEffect } from 'expo-router';
import { useLeagueStore } from '../../../../../stores/leagueStore';
import { Badge } from '../../../../../components';
import { TeamChip, leagueStyles as s } from '../../../../../components/league';
import { colors, spacing } from '../../../../../theme';
import { formatLocalDate, formatLocalTime, fullName } from '../../../../../utils/league';
import type { LeagueGameDto } from '@bhmhockey/shared';

const NO_GAMES: LeagueGameDto[] = [];

/** One past season, read-only: its teams with captains and rosters, and its schedule. */
export default function PastSeasonScreen() {
  const { seasonId } = useLocalSearchParams<{ id: string; seasonId: string }>();
  const router = useRouter();
  const navigation = useNavigation();
  const season = useLeagueStore((st) => (seasonId ? st.seasons[seasonId] : undefined));
  const games = useLeagueStore((st) => (seasonId ? st.games[seasonId] ?? NO_GAMES : NO_GAMES));
  const [error, setError] = useState<string | null>(null);
  const [tab, setTab] = useState<'teams' | 'schedule'>('teams');

  useLayoutEffect(() => {
    navigation.setOptions({ title: season?.name ?? 'Past Season' });
  }, [navigation, season?.name]);

  useFocusEffect(
    useCallback(() => {
      if (!seasonId) return;
      const store = useLeagueStore.getState();
      store.fetchSeason(seasonId).then((x) => { if (!x) setError(useLeagueStore.getState().error ?? 'Failed to load the season'); });
      store.fetchGames(seasonId);
    }, [seasonId])
  );

  if (!season) {
    return (
      <View style={s.centered}>
        {error ? <Text style={[s.muted, { textAlign: 'center' }]} allowFontScaling={false}>{error}</Text> : <ActivityIndicator color={colors.primary.teal} />}
      </View>
    );
  }

  const played = games.filter((g) => g.status !== 'Cancelled');

  return (
    <ScrollView style={s.screen} contentContainerStyle={s.content}>
      <View style={s.card}>
        <View style={[s.row, { justifyContent: 'space-between' }]}>
          <Text style={[s.title, { flex: 1 }]} allowFontScaling={false}>{season.name}</Text>
          <Badge variant="default">{season.status === 'Archived' ? 'Archived' : 'Current'}</Badge>
        </View>
        <Text style={[s.muted, { marginTop: spacing.xs }]} allowFontScaling={false}>
          {played.length} of {season.lengthGames} games played · started {formatLocalDate(season.startDate, true)}
        </Text>
      </View>

      <View style={[s.row, { marginBottom: spacing.md }]}>
        {(['teams', 'schedule'] as const).map((t) => (
          <TouchableOpacity
            key={t}
            onPress={() => setTab(t)}
            style={[s.secondaryButton, { flex: 1, marginTop: 0 }, tab === t && { borderColor: colors.primary.teal }]}
          >
            <Text style={[s.secondaryButtonText, tab === t && { color: colors.primary.teal }]} allowFontScaling={false}>
              {t === 'teams' ? 'Teams' : 'Schedule'}
            </Text>
          </TouchableOpacity>
        ))}
      </View>

      {tab === 'teams' && season.teams.map((team) => (
        <View key={team.id} style={[s.card, { borderLeftWidth: 4, borderLeftColor: team.color }]}>
          <TeamChip name={team.name} color={team.color} />
          <Text style={[s.muted, { marginTop: spacing.sm }]} allowFontScaling={false}>
            C: {team.captain ? fullName(team.captain) : 'none'}{'   '}A: {team.alternateCaptain ? fullName(team.alternateCaptain) : 'none'}
          </Text>
          <View style={s.divider} />
          {team.members.map((m) => (
            <View key={m.userId} style={[s.row, { paddingVertical: 4 }]}>
              <Text style={[s.body, { flex: 1, color: colors.text.primary }]} allowFontScaling={false}>{fullName(m)}</Text>
              {m.isCaptain && <Badge variant="teal">C</Badge>}
              {m.isAlternateCaptain && <Badge variant="teal">A</Badge>}
              {m.seasonPaid === true && <Badge variant="green">Paid</Badge>}
              {m.seasonPaid === false && <Badge variant="error">Unpaid</Badge>}
            </View>
          ))}
          {team.members.length === 0 && <Text style={s.muted} allowFontScaling={false}>No players.</Text>}
        </View>
      ))}

      {tab === 'schedule' && (
        <>
          {games.length === 0 && <Text style={s.muted} allowFontScaling={false}>No games were scheduled.</Text>}
          {games.map((g) => {
            const cancelled = g.status === 'Cancelled';
            return (
              <TouchableOpacity
                key={g.eventId}
                style={[s.card, cancelled && { opacity: 0.55 }]}
                onPress={() => router.push(`/events/${g.eventId}`)}
                activeOpacity={0.7}
              >
                <Text style={[s.muted, { fontWeight: '600' }]} allowFontScaling={false}>
                  {cancelled ? 'Cancelled' : `Game ${g.gameNumber}`} · {formatLocalDate(g.localDate)} · {formatLocalTime(g.localTime)}
                </Text>
                <View style={[s.row, { marginTop: spacing.sm }]}>
                  <TeamChip name={g.team1.name} color={g.team1.color} size="small" />
                  <Text style={s.muted} allowFontScaling={false}>vs</Text>
                  <TeamChip name={g.team2.name} color={g.team2.color} size="small" />
                </View>
                <Text style={[s.muted, { marginTop: spacing.xs }]} allowFontScaling={false} numberOfLines={1}>
                  {g.rink}{g.bye.length > 0 ? ` · Bye: ${g.bye.map((t) => t.name).join(', ')}` : ''}
                </Text>
              </TouchableOpacity>
            );
          })}
        </>
      )}
    </ScrollView>
  );
}

/** A failure while drawing this screen shows an error with Try Again, not a blank screen. */
export { LeagueErrorBoundary as ErrorBoundary } from '../../../../../components/league';
