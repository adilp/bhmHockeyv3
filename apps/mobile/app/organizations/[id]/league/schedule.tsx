import { useCallback, useState } from 'react';
import { View, Text, ScrollView, TouchableOpacity, Alert, ActivityIndicator, RefreshControl } from 'react-native';
import { useLocalSearchParams, useRouter, useFocusEffect } from 'expo-router';
import { Ionicons } from '@expo/vector-icons';
import type { LeagueGameDto } from '@bhmhockey/shared';
import { useLeagueStore } from '../../../../stores/leagueStore';
import { Badge } from '../../../../components';
import { TeamChip, leagueStyles as s } from '../../../../components/league';
import { colors, spacing } from '../../../../theme';
import { formatLocalDate, formatLocalTime } from '../../../../utils/league';

const EMPTY: LeagueGameDto[] = [];

/** The season's games in date order, with each day's bye team. The commissioner adds, moves and cancels. */
export default function LeagueScheduleScreen() {
  const { id } = useLocalSearchParams<{ id: string }>();
  const router = useRouter();
  const season = useLeagueStore((st) => (id ? st.currentSeason[id] : undefined));
  const games = useLeagueStore((st) => (season ? st.games[season.id] ?? EMPTY : EMPTY));
  const loaded = useLeagueStore((st) => !!season && st.games[season.id] !== undefined);
  const { fetchCurrentSeason, fetchGames, cancelGame } = useLeagueStore.getState();
  const [refreshing, setRefreshing] = useState(false);

  const load = useCallback(async () => {
    if (!id) return;
    const current = useLeagueStore.getState().currentSeason[id] ?? (await fetchCurrentSeason(id));
    if (current) await fetchGames(current.id);
  }, [id]);

  useFocusEffect(useCallback(() => { load(); }, [load]));

  const refresh = async () => {
    setRefreshing(true);
    try { await load(); } finally { setRefreshing(false); }
  };

  if (!season) {
    return (
      <View style={s.centered}>
        {season === undefined ? <ActivityIndicator color={colors.primary.teal} /> : <Text style={s.muted}>The league has no current season.</Text>}
      </View>
    );
  }

  const manage = season.canManage;
  const played = games.filter((g) => g.status !== 'Cancelled');

  const gameActions = (g: LeagueGameDto) => {
    if (!manage || g.status === 'Cancelled') {
      router.push(`/events/${g.eventId}`);
      return;
    }
    Alert.alert(`Game ${g.gameNumber}: ${g.team1.name} vs ${g.team2.name}`, `${formatLocalDate(g.localDate)} at ${formatLocalTime(g.localTime)}`, [
      { text: 'Open Game', onPress: () => router.push(`/events/${g.eventId}`) },
      { text: 'Move or Edit', onPress: () => router.push(`/organizations/${id}/league/schedule-entry?eventId=${g.eventId}`) },
      {
        text: 'Cancel Game',
        style: 'destructive',
        onPress: () => Alert.alert('Cancel Game', `Cancel ${g.team1.name} vs ${g.team2.name} on ${formatLocalDate(g.localDate)}? Both teams are told.`, [
          { text: 'Keep', style: 'cancel' },
          {
            text: 'Cancel Game',
            style: 'destructive',
            onPress: async () => {
              const done = await cancelGame(season.id, g.eventId);
              if (!done) Alert.alert('Error', useLeagueStore.getState().error ?? 'Failed to cancel the game');
            },
          },
        ]),
      },
      { text: 'Close', style: 'cancel' },
    ]);
  };

  return (
    <ScrollView
      style={s.screen}
      contentContainerStyle={s.content}
      refreshControl={<RefreshControl refreshing={refreshing} onRefresh={refresh} tintColor={colors.primary.teal} />}
    >
      <View style={[s.row, { justifyContent: 'space-between', marginBottom: spacing.sm }]}>
        <Text style={s.title} allowFontScaling={false}>{season.name}</Text>
        <Text style={s.muted} allowFontScaling={false}>{played.length} of {season.lengthGames} games</Text>
      </View>
      <Text style={[s.muted, { marginBottom: spacing.md }]} allowFontScaling={false}>Times are Central.</Text>

      {!loaded && <ActivityIndicator color={colors.primary.teal} style={{ marginVertical: spacing.lg }} />}

      {loaded && games.length === 0 && (
        <View style={s.card}>
          <Text style={s.body} allowFontScaling={false}>
            {manage ? 'No games yet. Enter the whole season at once, and add more games later.' : 'The schedule has not been posted yet.'}
          </Text>
        </View>
      )}

      {games.map((g) => {
        const cancelled = g.status === 'Cancelled';
        return (
          <TouchableOpacity key={g.eventId} style={[s.card, cancelled && { opacity: 0.55 }]} onPress={() => gameActions(g)} activeOpacity={0.7}>
            <View style={[s.row, { justifyContent: 'space-between' }]}>
              <Text style={[s.muted, { fontWeight: '600' }]} allowFontScaling={false}>
                {cancelled ? 'Cancelled' : `Game ${g.gameNumber}`} · {formatLocalDate(g.localDate)} · {formatLocalTime(g.localTime)}
              </Text>
              {manage && !cancelled ? <Ionicons name="ellipsis-horizontal" size={18} color={colors.text.muted} /> : null}
            </View>
            <View style={[s.row, { marginTop: spacing.sm, flexWrap: 'wrap' }]}>
              <TeamChip name={g.team1.name} color={g.team1.color} />
              <Text style={s.muted} allowFontScaling={false}>vs</Text>
              <TeamChip name={g.team2.name} color={g.team2.color} />
              {cancelled && <Badge variant="error">Cancelled</Badge>}
            </View>
            <Text style={[s.muted, { marginTop: spacing.sm }]} allowFontScaling={false} numberOfLines={1}>
              {g.rink}{g.bye.length > 0 ? ` · Bye: ${g.bye.map((t) => t.name).join(', ')}` : ''}
            </Text>
          </TouchableOpacity>
        );
      })}

      {manage && (
        <TouchableOpacity
          style={games.length === 0 ? s.primaryButton : s.secondaryButton}
          onPress={() => router.push(`/organizations/${id}/league/schedule-entry`)}
        >
          {games.length > 0 && <Ionicons name="add" size={20} color={colors.text.secondary} />}
          <Text style={games.length === 0 ? s.primaryButtonText : s.secondaryButtonText} allowFontScaling={false}>
            {games.length === 0 ? 'Enter the Season Schedule' : 'Add Games'}
          </Text>
        </TouchableOpacity>
      )}
    </ScrollView>
  );
}

/** A failure while drawing this screen shows an error with Try Again, not a blank screen. */
export { LeagueErrorBoundary as ErrorBoundary } from '../../../../components/league';
