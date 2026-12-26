import { useEffect, useMemo, useRef, useState } from 'react';
import { Modal, View, Text, TouchableOpacity, ScrollView, TextInput, StyleSheet, ActivityIndicator, KeyboardAvoidingView, Platform } from 'react-native';
import { useSafeAreaInsets } from 'react-native-safe-area-context';
import type { LeaguePersonDto, LeagueTeamDto } from '@bhmhockey/shared';
import { colors, spacing, radius } from '../../theme';
import { fullName, isGoalie, isSkater } from '../../utils/league';
import { useLeagueStore } from '../../stores/leagueStore';
import { sheetStyles } from './PickerSheet';
import { TeamChip } from './TeamChip';

interface AddSubModalProps {
  visible: boolean;
  eventId: string;
  team: LeagueTeamDto;
  otherTeamName: string;
  /** The teams with no game that day: skater subs come from them. */
  byeTeams: LeagueTeamDto[];
  /** Already in the game or already asked. */
  excludedIds: Set<string>;
  onPick: (person: LeaguePersonDto, position: 'Skater' | 'Goalie') => void;
  onClose: () => void;
}

/**
 * A skater sub comes from the team on the bye and waits for the other captain;
 * a goalie sub can be any goalie in the app and goes straight in.
 */
export function AddSubModal({ visible, eventId, team, otherTeamName, byeTeams, excludedIds, onPick, onClose }: AddSubModalProps) {
  const insets = useSafeAreaInsets();
  const searchGoalies = useLeagueStore((st) => st.searchGoalies);
  const [query, setQuery] = useState('');
  const [found, setFound] = useState<LeaguePersonDto[]>([]);
  const [searching, setSearching] = useState(false);
  const timer = useRef<ReturnType<typeof setTimeout> | undefined>(undefined);

  useEffect(() => { if (!visible) { setQuery(''); setFound([]); } }, [visible]);

  useEffect(() => {
    clearTimeout(timer.current);
    if (query.trim().length < 2) { setFound([]); setSearching(false); return; }
    setSearching(true);
    timer.current = setTimeout(async () => {
      const list = await searchGoalies(eventId, query.trim());
      setFound(list.filter((p) => !excludedIds.has(p.userId)));
      setSearching(false);
    }, 350);
    return () => clearTimeout(timer.current);
  }, [query, eventId]);

  const byeSkaters = useMemo(
    () => byeTeams.flatMap((t) => t.members.filter((m) => !excludedIds.has(m.userId) && (isSkater(m.positions) || !isGoalie(m.positions))).map((m) => ({ m, t }))),
    [byeTeams, excludedIds]
  );
  const byeGoalies = useMemo(
    () => byeTeams.flatMap((t) => t.members.filter((m) => !excludedIds.has(m.userId) && isGoalie(m.positions))),
    [byeTeams, excludedIds]
  );

  return (
    <Modal visible={visible} transparent animationType="slide" onRequestClose={onClose}>
      <KeyboardAvoidingView style={sheetStyles.overlay} behavior={Platform.OS === 'ios' ? 'padding' : undefined}>
        <View style={[sheetStyles.sheet, { paddingBottom: Math.max(insets.bottom, spacing.md) }]}>
          <View style={sheetStyles.header}>
            <View style={{ flex: 1, flexDirection: 'row', alignItems: 'center', gap: spacing.sm }}>
              <Text style={[sheetStyles.title, { flex: 0 }]} allowFontScaling={false}>Add a Sub</Text>
              <TeamChip name={team.name} color={team.color} size="small" />
            </View>
            <TouchableOpacity onPress={onClose}><Text style={sheetStyles.done} allowFontScaling={false}>Close</Text></TouchableOpacity>
          </View>
          <ScrollView keyboardShouldPersistTaps="handled">
            <Text style={styles.section} allowFontScaling={false}>Skater from the bye team</Text>
            <Text style={styles.hint} allowFontScaling={false}>
              {byeTeams.length === 0
                ? 'No team has a bye that day, so there is no skater to sub in.'
                : `${otherTeamName}'s captain has to approve a skater sub.`}
            </Text>
            {byeSkaters.map(({ m, t }) => (
              <TouchableOpacity key={m.userId} style={styles.row} onPress={() => onPick(m, 'Skater')}>
                <Text style={styles.name} allowFontScaling={false}>{fullName(m)}</Text>
                <TeamChip name={t.name} color={t.color} size="small" />
              </TouchableOpacity>
            ))}

            <Text style={[styles.section, { marginTop: spacing.lg }]} allowFontScaling={false}>Goalie</Text>
            <Text style={styles.hint} allowFontScaling={false}>Any goalie in the app. Goalie subs go straight in.</Text>
            {byeGoalies.map((m) => (
              <TouchableOpacity key={m.userId} style={styles.row} onPress={() => onPick(m, 'Goalie')}>
                <Text style={styles.name} allowFontScaling={false}>{fullName(m)}</Text>
                <Text style={styles.tag} allowFontScaling={false}>G</Text>
              </TouchableOpacity>
            ))}
            <TextInput
              style={styles.search}
              value={query}
              onChangeText={setQuery}
              placeholder="Search goalies by name"
              placeholderTextColor={colors.text.muted}
              autoCorrect={false}
              allowFontScaling={false}
            />
            {searching && <ActivityIndicator color={colors.primary.teal} style={{ margin: spacing.sm }} />}
            {!searching && query.trim().length >= 2 && found.length === 0 && (
              <Text style={styles.hint} allowFontScaling={false}>No goalie by that name.</Text>
            )}
            {found.map((p) => (
              <TouchableOpacity key={p.userId} style={styles.row} onPress={() => onPick(p, 'Goalie')}>
                <Text style={styles.name} allowFontScaling={false}>{fullName(p)}</Text>
                <Text style={styles.tag} allowFontScaling={false}>G</Text>
              </TouchableOpacity>
            ))}
          </ScrollView>
        </View>
      </KeyboardAvoidingView>
    </Modal>
  );
}

const styles = StyleSheet.create({
  section: {
    fontSize: 13, fontWeight: '600', color: colors.text.muted, textTransform: 'uppercase', letterSpacing: 0.5,
    paddingHorizontal: spacing.md, marginTop: spacing.md,
  },
  hint: { fontSize: 13, color: colors.text.muted, paddingHorizontal: spacing.md, marginTop: spacing.xs, marginBottom: spacing.xs },
  row: {
    flexDirection: 'row', alignItems: 'center', justifyContent: 'space-between', paddingHorizontal: spacing.md,
    paddingVertical: spacing.md, borderBottomWidth: 1, borderBottomColor: colors.border.default,
  },
  name: { fontSize: 16, color: colors.text.primary, flex: 1 },
  tag: { color: colors.primary.purple, fontWeight: '700' },
  search: {
    backgroundColor: colors.bg.elevated, borderRadius: radius.md, borderWidth: 1, borderColor: colors.border.default,
    color: colors.text.primary, fontSize: 15, padding: spacing.sm, marginHorizontal: spacing.md, marginTop: spacing.sm,
  },
});
