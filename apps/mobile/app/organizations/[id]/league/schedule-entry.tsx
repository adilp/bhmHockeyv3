import { useEffect, useLayoutEffect, useMemo, useState } from 'react';
import { View, Text, ScrollView, TextInput, TouchableOpacity, Alert, ActivityIndicator, KeyboardAvoidingView, Platform } from 'react-native';
import { useLocalSearchParams, useRouter, useNavigation } from 'expo-router';
import { Ionicons } from '@expo/vector-icons';
import { organizationService } from '@bhmhockey/api-client';
import type { LeagueTeamDto } from '@bhmhockey/shared';
import { useLeagueStore } from '../../../../stores/leagueStore';
import { LocalDateTimeField, TeamChip, leagueStyles as s } from '../../../../components/league';
import { colors, spacing, radius } from '../../../../theme';
import {
  isLocalTime,
  newRowKey,
  nextScheduleRow,
  planSeason,
  scheduleRowProblem,
  toScheduleRequest,
  type ScheduleRow,
} from '../../../../utils/league';
import { afterDialogCloses } from '../../../../utils/afterDialog';

/**
 * The commissioner's schedule entry. By default a whole season at once (filled
 * in weekly from the start date, rotating the matchups, then adjusted game by
 * game); also one more game later, or (with ?eventId=) moving one game.
 * Date and time are Central.
 */
export default function ScheduleEntryScreen() {
  const { id, eventId } = useLocalSearchParams<{ id: string; eventId?: string }>();
  const router = useRouter();
  const navigation = useNavigation();
  const season = useLeagueStore((st) => (id ? st.currentSeason[id] : undefined));
  const games = useLeagueStore((st) => (season ? st.games[season.id] : undefined));
  const { scheduleGames, updateGame, fetchGames } = useLeagueStore.getState();

  const editingGame = eventId ? games?.find((g) => g.eventId === eventId) : undefined;
  const teams: LeagueTeamDto[] = season?.teams ?? [];
  const teamIds = useMemo(() => teams.map((t) => t.id), [teams]);
  const live = (games ?? []).filter((g) => g.status !== 'Cancelled');
  const remaining = season ? Math.max(0, season.lengthGames - live.length) : 0;

  const [rows, setRows] = useState<ScheduleRow[]>([]);
  const [fillTime, setFillTime] = useState('');
  const [fillRink, setFillRink] = useState('');
  const [saving, setSaving] = useState(false);

  useLayoutEffect(() => {
    navigation.setOptions({ title: eventId ? 'Move Game' : 'Add Games' });
  }, [navigation, eventId]);

  useEffect(() => {
    if (season && games === undefined) fetchGames(season.id);
  }, [season?.id]);

  // The org's event defaults pre-fill the time and rink
  useEffect(() => {
    if (!id) return;
    organizationService.getById(id).then((org) => {
      if (org.defaultStartTime) setFillTime((t) => t || org.defaultStartTime!.slice(0, 5));
      if (org.defaultVenue) setFillRink((r) => r || org.defaultVenue!);
    }).catch(() => {});
  }, [id]);

  // Moving one game: start from it
  useEffect(() => {
    if (editingGame && rows.length === 0) {
      setRows([{
        key: newRowKey(), date: editingGame.localDate, time: editingGame.localTime, rink: editingGame.rink,
        team1Id: editingGame.team1.id, team2Id: editingGame.team2.id,
      }]);
    }
  }, [editingGame?.eventId]);

  if (!season || games === undefined) {
    return <View style={s.centered}><ActivityIndicator color={colors.primary.teal} /></View>;
  }
  if (!season.canManage) {
    return <View style={s.centered}><Text style={s.muted}>Only the commissioner enters the schedule.</Text></View>;
  }
  if (teams.length < 2) {
    return <View style={s.centered}><Text style={[s.body, { textAlign: 'center' }]}>Add at least two teams before entering the schedule.</Text></View>;
  }

  // What the next game continues from: the rows being entered, else the posted games
  const context: ScheduleRow[] = rows.length > 0 ? rows : live.map((g) => ({
    key: g.eventId, date: g.localDate, time: g.localTime, rink: g.rink, team1Id: g.team1.id, team2Id: g.team2.id,
  }));

  const fillSeason = () => {
    const start = live.length > 0 ? nextScheduleRow(context, teamIds, season.startDate).date : season.startDate;
    setRows(planSeason({ startDate: start, time: fillTime, rink: fillRink, teamIds, games: remaining }));
  };

  const addRow = () => {
    // continues the posted games' rotation, then the rows being entered
    const next = rows.length === 0
      ? nextScheduleRow(context, teamIds, season.startDate)
      : nextScheduleRow(rows, teamIds, season.startDate, live.length);
    setRows([...rows, { ...next, time: next.time || fillTime, rink: next.rink || fillRink }]);
  };

  const update = (key: string, patch: Partial<ScheduleRow>) =>
    setRows((rs) => rs.map((r) => (r.key === key ? { ...r, ...patch } : r)));
  const remove = (key: string) => setRows((rs) => rs.filter((r) => r.key !== key));

  const problems = rows.map(scheduleRowProblem);
  const ready = rows.length > 0 && problems.every((p) => p === null) && !saving;

  const fail = () => Alert.alert('Error', useLeagueStore.getState().error ?? 'Something went wrong');

  const save = () => {
    if (!ready) return;
    if (editingGame) {
      const r = rows[0];
      setSaving(true);
      updateGame(season.id, editingGame.eventId, {
        date: r.date, time: r.time, rink: r.rink.trim(), team1Id: r.team1Id, team2Id: r.team2Id,
      }).then((done) => { if (done) router.back(); else fail(); }).finally(() => setSaving(false));
      return;
    }
    const notice = rows.length === 1
      ? 'Members get a "New Game" notice.'
      : 'Members get one notice that the schedule is posted.';
    const over = live.length + rows.length > season.lengthGames
      ? ` That makes ${live.length + rows.length} games, more than the season's ${season.lengthGames}.`
      : '';
    Alert.alert(`Post ${rows.length} ${rows.length === 1 ? 'Game' : 'Games'}`, `${notice}${over}`, [
      { text: 'Cancel', style: 'cancel' },
      {
        text: 'Post',
        // the save goes back (or shows an error) only once this alert has closed
        onPress: () => afterDialogCloses(async () => {
          setSaving(true);
          try {
            const done = await scheduleGames(season.id, rows.map(toScheduleRequest));
            if (done) router.back(); else fail();
          } finally { setSaving(false); }
        }),
      },
    ]);
  };

  return (
    <KeyboardAvoidingView style={s.screen} behavior={Platform.OS === 'ios' ? 'padding' : undefined} keyboardVerticalOffset={80}>
      <ScrollView contentContainerStyle={s.content} keyboardShouldPersistTaps="handled">
        {!editingGame && rows.length === 0 && (
          <View style={s.card}>
            <Text style={s.title} allowFontScaling={false}>
              {live.length === 0 ? 'Enter the whole season' : `${remaining} of ${season.lengthGames} games left to schedule`}
            </Text>
            <Text style={[s.body, { marginTop: spacing.sm }]} allowFontScaling={false}>
              {remaining > 0
                ? `Fill in ${remaining} games a week apart with the matchups rotating, then change any game's date (skip a holiday), time, rink or teams before posting.`
                : 'Every game of the season is on the schedule. You can still add one, for a makeup game say.'}
            </Text>
            <Text style={s.fieldLabel} allowFontScaling={false}>Usual time (Central)</Text>
            <LocalDateTimeField mode="time" value={fillTime} onChange={setFillTime} />
            <Text style={s.fieldLabel} allowFontScaling={false}>Usual rink</Text>
            <TextInput
              style={s.input}
              value={fillRink}
              onChangeText={setFillRink}
              placeholder="Rink"
              placeholderTextColor={colors.text.muted}
              allowFontScaling={false}
            />
            {remaining > 0 && (
              <TouchableOpacity
                style={[s.primaryButton, !(isLocalTime(fillTime) && fillRink.trim()) && s.disabled]}
                disabled={!(isLocalTime(fillTime) && fillRink.trim())}
                onPress={fillSeason}
              >
                <Text style={s.primaryButtonText} allowFontScaling={false}>Fill In {remaining} Games</Text>
              </TouchableOpacity>
            )}
            <TouchableOpacity style={s.secondaryButton} onPress={addRow}>
              <Ionicons name="add" size={20} color={colors.text.secondary} />
              <Text style={s.secondaryButtonText} allowFontScaling={false}>Add One Game</Text>
            </TouchableOpacity>
          </View>
        )}

        {rows.map((row, i) => (
          <View key={row.key} style={s.card}>
            <View style={[s.row, { justifyContent: 'space-between' }]}>
              <Text style={[s.body, { fontWeight: '700', color: colors.text.primary }]} allowFontScaling={false}>
                {editingGame ? `Game ${editingGame.gameNumber}` : `Game ${live.length + i + 1}`}
              </Text>
              {!editingGame && (
                <TouchableOpacity onPress={() => remove(row.key)} hitSlop={{ top: 10, bottom: 10, left: 10, right: 10 }}>
                  <Ionicons name="close" size={20} color={colors.text.muted} />
                </TouchableOpacity>
              )}
            </View>
            <View style={[s.row, { marginTop: spacing.sm, alignItems: 'flex-start' }]}>
              <LocalDateTimeField mode="date" value={row.date} onChange={(date) => update(row.key, { date })} style={{ flex: 3 }} />
              <LocalDateTimeField mode="time" value={row.time} onChange={(time) => update(row.key, { time })} style={{ flex: 2 }} />
            </View>
            <TextInput
              style={[s.input, { marginTop: spacing.sm }]}
              value={row.rink}
              onChangeText={(rink) => update(row.key, { rink })}
              placeholder="Rink"
              placeholderTextColor={colors.text.muted}
              allowFontScaling={false}
            />
            <TeamSelect teams={teams} value={row.team1Id} onChange={(team1Id) => update(row.key, { team1Id })} label="Team 1" />
            <TeamSelect teams={teams} value={row.team2Id} onChange={(team2Id) => update(row.key, { team2Id })} label="Team 2" />
            {problems[i] && (
              <Text style={{ color: colors.status.warning, marginTop: spacing.sm, fontSize: 13 }} allowFontScaling={false}>{problems[i]}</Text>
            )}
          </View>
        ))}

        {!editingGame && rows.length > 0 && (
          <TouchableOpacity style={s.secondaryButton} onPress={addRow}>
            <Ionicons name="add" size={20} color={colors.text.secondary} />
            <Text style={s.secondaryButtonText} allowFontScaling={false}>Add Game</Text>
          </TouchableOpacity>
        )}

        {rows.length > 0 && (
          <TouchableOpacity style={[s.primaryButton, !ready && s.disabled]} onPress={save} disabled={!ready}>
            {saving ? <ActivityIndicator color={colors.bg.darkest} /> : (
              <Text style={s.primaryButtonText} allowFontScaling={false}>
                {editingGame ? 'Save Game' : `Post ${rows.length} ${rows.length === 1 ? 'Game' : 'Games'}`}
              </Text>
            )}
          </TouchableOpacity>
        )}
      </ScrollView>
    </KeyboardAvoidingView>
  );
}

function TeamSelect({ teams, value, onChange, label }: {
  teams: LeagueTeamDto[]; value: string; onChange: (id: string) => void; label: string;
}) {
  return (
    <View style={{ marginTop: spacing.sm }}>
      <Text style={[s.muted, { marginBottom: spacing.xs }]} allowFontScaling={false}>{label}</Text>
      <View style={[s.row, { flexWrap: 'wrap' }]}>
        {teams.map((t) => (
          <TouchableOpacity
            key={t.id}
            onPress={() => onChange(t.id)}
            style={{
              borderRadius: radius.round,
              borderWidth: 2,
              borderColor: value === t.id ? colors.primary.teal : 'transparent',
              opacity: value === t.id ? 1 : 0.55,
              padding: 1,
            }}
          >
            <TeamChip name={t.name} color={t.color} />
          </TouchableOpacity>
        ))}
      </View>
    </View>
  );
}

/** A failure while drawing this screen shows an error with Try Again, not a blank screen. */
export { LeagueErrorBoundary as ErrorBoundary } from '../../../../components/league';
