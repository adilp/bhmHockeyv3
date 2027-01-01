import { useEffect, useLayoutEffect, useState } from 'react';
import { View, Text, ScrollView, TextInput, TouchableOpacity, ActivityIndicator, Alert, KeyboardAvoidingView, Platform } from 'react-native';
import { useLocalSearchParams, useRouter, useNavigation } from 'expo-router';
import { useLeagueStore } from '../../../../stores/leagueStore';
import { LocalDateTimeField, leagueStyles as s } from '../../../../components/league';
import { colors, spacing } from '../../../../theme';
import { isLocalDate } from '../../../../utils/league';
import { afterDialogCloses } from '../../../../utils/afterDialog';

/**
 * Start a season (the first, or the next one: the current season is archived
 * and rolled over), or edit the current one's name, start and length.
 */
export default function SeasonFormScreen() {
  const { id, seasonId } = useLocalSearchParams<{ id: string; seasonId?: string }>();
  const router = useRouter();
  const navigation = useNavigation();
  const editing = useLeagueStore((st) => (seasonId ? st.seasons[seasonId] : undefined));
  const current = useLeagueStore((st) => (id ? st.currentSeason[id] : undefined));
  const settings = useLeagueStore((st) => (id ? st.settings[id] : undefined));
  const { fetchSettings, fetchCurrentSeason, createSeason, updateSeason } = useLeagueStore.getState();

  const [name, setName] = useState(editing?.name ?? '');
  const [startDate, setStartDate] = useState(editing?.startDate ?? '');
  const [games, setGames] = useState(editing ? String(editing.lengthGames) : '');
  const [saving, setSaving] = useState(false);

  useLayoutEffect(() => {
    navigation.setOptions({ title: seasonId ? 'Edit Season' : current ? 'Next Season' : 'New Season' });
  }, [navigation, seasonId, current]);

  useEffect(() => {
    if (!id) return;
    fetchSettings(id);
    if (current === undefined) fetchCurrentSeason(id);
  }, [id]);

  // a new season starts from the league's length setting
  useEffect(() => {
    if (!seasonId && !games && settings?.seasonLengthGames) setGames(String(settings.seasonLengthGames));
  }, [settings?.seasonLengthGames]);

  const gamesNum = parseInt(games, 10);
  const valid = isLocalDate(startDate) && Number.isInteger(gamesNum) && gamesNum >= 1 && gamesNum <= 52;

  const fail = () => Alert.alert('Error', useLeagueStore.getState().error ?? 'Something went wrong');

  const save = async () => {
    if (!id || !valid) return;
    if (seasonId) {
      setSaving(true);
      try {
        const done = await updateSeason(seasonId, { name: name.trim() || null, startDate, lengthGames: gamesNum });
        if (done) router.back(); else fail();
      } finally { setSaving(false); }
      return;
    }
    confirmLength();
  };

  // Adding a season asks the commissioner to confirm its length (the league's setting)
  const confirmLength = () => {
    const setting = settings?.seasonLengthGames;
    const line = setting && setting !== gamesNum
      ? `This season will have ${gamesNum} games. The league's setting is ${setting}.`
      : `This season will have ${gamesNum} games.`;
    Alert.alert('Season Length', `${line} Games don't have to be in consecutive weeks: breaks are fine.`, [
      { text: 'Change', style: 'cancel' },
      // the next alert or the save (which goes back) waits for this one to close
      { text: `${gamesNum} Games`, onPress: () => afterDialogCloses(() => (current ? confirmRollOver() : create(false))) },
    ]);
  };

  const confirmRollOver = () => {
    if (!current || !settings) return create(true);
    const carried = [
      settings.rollOverTeams && 'teams and colors',
      settings.rollOverTeams && settings.rollOverRosters && 'rosters',
      settings.rollOverTeams && settings.rollOverCaptains && 'captains',
    ].filter(Boolean) as string[];
    const what = carried.length ? `Carried over: ${carried.join(', ')}. Everyone starts unpaid.` : 'Nothing is carried over (roll-over is off in Settings).';
    Alert.alert('End Current Season', `${current.name} will be archived and become read-only. ${what}`, [
      { text: 'Cancel', style: 'cancel' },
      { text: 'Start Season', onPress: () => afterDialogCloses(() => create(true)) },
    ]);
  };

  const create = async (endCurrentSeason: boolean) => {
    setSaving(true);
    try {
      const done = await createSeason(id!, { name: name.trim() || null, startDate, lengthGames: gamesNum, endCurrentSeason });
      if (done) router.back(); else fail();
    } finally { setSaving(false); }
  };

  return (
    <KeyboardAvoidingView style={s.screen} behavior={Platform.OS === 'ios' ? 'padding' : undefined} keyboardVerticalOffset={80}>
      <ScrollView contentContainerStyle={s.content} keyboardShouldPersistTaps="handled">
        {!seasonId && current && (
          <View style={s.card}>
            <Text style={s.body} allowFontScaling={false}>
              Starting a new season ends {current.name}: it is archived, and teams roll over as set in Settings. Every game of {current.name} must be played or cancelled first.
            </Text>
          </View>
        )}

        <Text style={s.fieldLabel} allowFontScaling={false}>Name</Text>
        <TextInput
          style={s.input}
          value={name}
          onChangeText={setName}
          placeholder={seasonId ? '' : 'e.g. Spring 2027 (optional)'}
          placeholderTextColor={colors.text.muted}
          maxLength={100}
          allowFontScaling={false}
        />

        <Text style={s.fieldLabel} allowFontScaling={false}>First game</Text>
        <LocalDateTimeField mode="date" value={startDate} onChange={setStartDate} />

        <Text style={s.fieldLabel} allowFontScaling={false}>Number of games</Text>
        <TextInput
          style={s.input}
          value={games}
          onChangeText={setGames}
          keyboardType="number-pad"
          placeholder="e.g. 9"
          placeholderTextColor={colors.text.muted}
          allowFontScaling={false}
        />
        <Text style={[s.muted, { marginTop: spacing.xs }]} allowFontScaling={false}>
          A season is a number of games, not weeks in a row: skip a week for a holiday or a rink conflict.
        </Text>

        <TouchableOpacity style={[s.primaryButton, (!valid || saving) && s.disabled]} onPress={save} disabled={!valid || saving}>
          {saving ? <ActivityIndicator color={colors.bg.darkest} /> : (
            <Text style={s.primaryButtonText} allowFontScaling={false}>{seasonId ? 'Save Season' : 'Start Season'}</Text>
          )}
        </TouchableOpacity>
      </ScrollView>
    </KeyboardAvoidingView>
  );
}

/** A failure while drawing this screen shows an error with Try Again, not a blank screen. */
export { LeagueErrorBoundary as ErrorBoundary } from '../../../../components/league';
