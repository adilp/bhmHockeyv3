import { useCallback, useState } from 'react';
import { View, Text, ScrollView, TouchableOpacity, ActivityIndicator, RefreshControl } from 'react-native';
import { useLocalSearchParams, useRouter, useFocusEffect } from 'expo-router';
import { Ionicons } from '@expo/vector-icons';
import { useLeagueStore } from '../../../../../stores/leagueStore';
import { leagueStyles as s } from '../../../../../components/league';
import { colors, spacing } from '../../../../../theme';
import { formatLocalDate } from '../../../../../utils/league';

/** The league's archived seasons. The server lists them only to the commissioner and the captains. */
export default function PastSeasonsScreen() {
  const { id } = useLocalSearchParams<{ id: string }>();
  const router = useRouter();
  const list = useLeagueStore((st) => (id ? st.seasonList[id] : undefined));
  const fetchSeasons = useLeagueStore((st) => st.fetchSeasons);
  const [refreshing, setRefreshing] = useState(false);

  useFocusEffect(useCallback(() => { if (id) fetchSeasons(id); }, [id, fetchSeasons]));

  const refresh = async () => {
    if (!id) return;
    setRefreshing(true);
    try { await fetchSeasons(id); } finally { setRefreshing(false); }
  };

  if (!list) return <View style={s.centered}><ActivityIndicator color={colors.primary.teal} /></View>;
  const past = list.filter((x) => x.status === 'Archived');

  return (
    <ScrollView
      style={s.screen}
      contentContainerStyle={s.content}
      refreshControl={<RefreshControl refreshing={refreshing} onRefresh={refresh} tintColor={colors.primary.teal} />}
    >
      <Text style={[s.muted, { marginBottom: spacing.md }]} allowFontScaling={false}>
        Past seasons are read-only, and only the commissioner and the team captains see them.
      </Text>
      {past.length === 0 && <Text style={s.muted} allowFontScaling={false}>No past seasons.</Text>}
      {past.map((season) => (
        <TouchableOpacity
          key={season.id}
          style={s.card}
          activeOpacity={0.7}
          onPress={() => router.push(`/organizations/${id}/league/past/${season.id}`)}
        >
          <View style={[s.row, { justifyContent: 'space-between' }]}>
            <Text style={[s.title, { flex: 1 }]} allowFontScaling={false}>{season.name}</Text>
            <Ionicons name="chevron-forward" size={18} color={colors.text.muted} />
          </View>
          <Text style={[s.muted, { marginTop: spacing.xs }]} allowFontScaling={false}>
            {season.lengthGames} games · started {formatLocalDate(season.startDate, true)} · {season.teamCount} {season.teamCount === 1 ? 'team' : 'teams'}
          </Text>
          {season.archivedAt && (
            <Text style={[s.muted, { marginTop: 2 }]} allowFontScaling={false}>
              Archived {new Date(season.archivedAt).toLocaleDateString('en-US', { month: 'short', day: 'numeric', year: 'numeric' })}
            </Text>
          )}
        </TouchableOpacity>
      ))}
    </ScrollView>
  );
}

/** A failure while drawing this screen shows an error with Try Again, not a blank screen. */
export { LeagueErrorBoundary as ErrorBoundary } from '../../../../../components/league';
