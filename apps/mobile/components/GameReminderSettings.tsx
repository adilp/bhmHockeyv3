import { useEffect } from 'react';
import { View, Text, StyleSheet, Switch, TouchableOpacity, Alert } from 'react-native';
import { colors, spacing, radius } from '../theme';
import { useGameReminderStore } from '../stores/gameReminderStore';
import { LocalDateTimeField } from './league/LocalDateTimeField';
import { formatLocalTime } from '../utils/league';

/**
 * Profile tab: "Game Reminder". One push a day at the person's time (Central) listing
 * the games they are on the roster for - tomorrow's or today's - for every kind of game.
 * Saved as it is changed. Hidden until the server answers.
 */
export function GameReminderSettings() {
  const settings = useGameReminderStore((s) => s.settings);
  const fetch = useGameReminderStore((s) => s.fetch);
  const save = useGameReminderStore((s) => s.save);

  useEffect(() => { fetch(); }, [fetch]);

  if (!settings) return null;

  const change = async (patch: Parameters<typeof save>[0]) => {
    const ok = await save(patch);
    if (!ok) Alert.alert('Not saved', useGameReminderStore.getState().error ?? 'Please try again.');
  };

  return (
    <View style={styles.container}>
      <Text style={styles.title} allowFontScaling={false}>Game Reminder</Text>
      <View style={styles.row}>
        <View style={{ flex: 1 }}>
          <Text style={styles.rowText} allowFontScaling={false}>Remind me about my games</Text>
          <Text style={styles.hint} allowFontScaling={false}>
            One notification listing the games you're on the roster for, pickup and league alike.
          </Text>
        </View>
        <Switch
          value={settings.enabled}
          onValueChange={(enabled) => change({ enabled })}
          trackColor={{ false: colors.bg.active, true: colors.primary.teal }}
        />
      </View>

      {settings.enabled && (
        <>
          <Text style={styles.label} allowFontScaling={false}>When</Text>
          <View style={styles.segment}>
            {([true, false] as const).map((dayBefore) => (
              <TouchableOpacity
                key={String(dayBefore)}
                style={[styles.option, settings.dayBefore === dayBefore && styles.optionOn]}
                onPress={() => settings.dayBefore !== dayBefore && change({ dayBefore })}
              >
                <Text style={[styles.optionText, settings.dayBefore === dayBefore && styles.optionTextOn]} allowFontScaling={false}>
                  {dayBefore ? 'The day before' : 'The day of the game'}
                </Text>
              </TouchableOpacity>
            ))}
          </View>
          <Text style={styles.label} allowFontScaling={false}>At (Central time)</Text>
          <LocalDateTimeField mode="time" value={settings.time} onChange={(time) => change({ time })} />
          <Text style={styles.hint} allowFontScaling={false}>
            {settings.dayBefore
              ? `At ${formatLocalTime(settings.time)} the day before, for the next day's games.`
              : `At ${formatLocalTime(settings.time)} on game day, for games that haven't started yet.`}
            {' '}Nothing is sent on a day with no games. The reminder an hour before each game still comes too.
          </Text>
        </>
      )}
    </View>
  );
}

const styles = StyleSheet.create({
  container: {
    backgroundColor: colors.bg.dark,
    borderRadius: radius.lg,
    padding: spacing.md,
    marginBottom: spacing.md,
    borderWidth: 1,
    borderColor: colors.border.default,
  },
  title: { fontSize: 18, fontWeight: '600', color: colors.text.primary, marginBottom: spacing.sm },
  row: { flexDirection: 'row', alignItems: 'center', gap: spacing.sm },
  rowText: { fontSize: 15, color: colors.text.primary },
  hint: { fontSize: 13, color: colors.text.muted, marginTop: spacing.xs },
  label: {
    fontSize: 12, fontWeight: '600', color: colors.text.muted, textTransform: 'uppercase',
    letterSpacing: 0.5, marginTop: spacing.md, marginBottom: spacing.xs,
  },
  segment: { flexDirection: 'row', gap: spacing.sm },
  option: {
    flex: 1, paddingVertical: spacing.sm, borderRadius: radius.md, borderWidth: 1,
    borderColor: colors.border.default, backgroundColor: colors.bg.elevated, alignItems: 'center',
  },
  optionOn: { borderColor: colors.primary.teal, backgroundColor: colors.subtle.teal },
  optionText: { fontSize: 14, color: colors.text.secondary, fontWeight: '600' },
  optionTextOn: { color: colors.primary.teal },
});
