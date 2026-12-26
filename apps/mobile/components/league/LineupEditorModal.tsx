import { useEffect, useMemo, useState } from 'react';
import { Modal, View, Text, TouchableOpacity, ScrollView, StyleSheet, ActivityIndicator } from 'react-native';
import { Ionicons } from '@expo/vector-icons';
import { useSafeAreaInsets } from 'react-native-safe-area-context';
import type { LeagueLineupPlayerDto, LeagueTeamDto, LineupPlayerRequest } from '@bhmhockey/shared';
import { colors, spacing, radius } from '../../theme';
import { defaultLineupPosition, fullName } from '../../utils/league';
import { sheetStyles } from './PickerSheet';
import { TeamChip } from './TeamChip';

interface LineupEditorModalProps {
  visible: boolean;
  team: LeagueTeamDto;
  /** The team's lineup as it stands (subs are kept by the server and not edited here). */
  current: LeagueLineupPlayerDto[];
  onSave: (players: LineupPlayerRequest[]) => Promise<boolean>;
  onClose: () => void;
}

type Pick = { in: boolean; position: 'Skater' | 'Goalie' };

/** The captain picks who plays from the team, and as what. Goalies are listed first. */
export function LineupEditorModal({ visible, team, current, onSave, onClose }: LineupEditorModalProps) {
  const insets = useSafeAreaInsets();
  const [picks, setPicks] = useState<Record<string, Pick>>({});
  const [saving, setSaving] = useState(false);

  useEffect(() => {
    if (!visible) return;
    const own = current.filter((p) => !p.isSub);
    const next: Record<string, Pick> = {};
    for (const m of team.members) {
      const set = own.find((p) => p.userId === m.userId);
      // nobody picked yet: start with the whole team in
      next[m.userId] = { in: own.length === 0 ? true : !!set, position: set?.position ?? defaultLineupPosition(m) };
    }
    setPicks(next);
  }, [visible, team, current]);

  const ordered = useMemo(
    () => [...team.members].sort((a, b) =>
      (picks[a.userId]?.position === 'Goalie' ? 0 : 1) - (picks[b.userId]?.position === 'Goalie' ? 0 : 1)),
    [team.members, picks]
  );
  const count = Object.values(picks).filter((p) => p.in).length;

  const save = async () => {
    setSaving(true);
    try {
      const players = ordered.filter((m) => picks[m.userId]?.in).map((m) => ({ userId: m.userId, position: picks[m.userId].position }));
      if (await onSave(players)) onClose();
    } finally { setSaving(false); }
  };

  return (
    <Modal visible={visible} transparent animationType="slide" onRequestClose={onClose}>
      <View style={sheetStyles.overlay}>
        <View style={[sheetStyles.sheet, { paddingBottom: Math.max(insets.bottom, spacing.md) }]}>
          <View style={sheetStyles.header}>
            <View style={{ flex: 1, flexDirection: 'row', alignItems: 'center', gap: spacing.sm }}>
              <Text style={[sheetStyles.title, { flex: 0 }]} allowFontScaling={false}>Lineup</Text>
              <TeamChip name={team.name} color={team.color} size="small" />
            </View>
            <TouchableOpacity onPress={onClose}><Text style={sheetStyles.done} allowFontScaling={false}>Cancel</Text></TouchableOpacity>
          </View>
          <Text style={sheetStyles.hint} allowFontScaling={false}>
            Tap a player to put them in or out; tap S / G for skater or goalie. Subs stay as they are.
          </Text>
          <ScrollView style={{ marginTop: spacing.sm }}>
            {ordered.map((m) => {
              const p = picks[m.userId] ?? { in: false, position: 'Skater' as const };
              return (
                <View key={m.userId} style={styles.row}>
                  <TouchableOpacity
                    style={styles.who}
                    onPress={() => setPicks((ps) => ({ ...ps, [m.userId]: { ...p, in: !p.in } }))}
                  >
                    <Ionicons name={p.in ? 'checkmark-circle' : 'ellipse-outline'} size={24} color={p.in ? colors.primary.teal : colors.text.muted} />
                    <Text style={[styles.name, !p.in && styles.out]} allowFontScaling={false}>{fullName(m)}</Text>
                  </TouchableOpacity>
                  <TouchableOpacity
                    style={[styles.pos, p.position === 'Goalie' && styles.posGoalie]}
                    onPress={() => setPicks((ps) => ({ ...ps, [m.userId]: { ...p, position: p.position === 'Goalie' ? 'Skater' : 'Goalie' } }))}
                  >
                    <Text style={styles.posText} allowFontScaling={false}>{p.position === 'Goalie' ? 'G' : 'S'}</Text>
                  </TouchableOpacity>
                </View>
              );
            })}
          </ScrollView>
          <TouchableOpacity style={styles.save} onPress={save} disabled={saving}>
            {saving ? <ActivityIndicator color={colors.bg.darkest} /> : (
              <Text style={styles.saveText} allowFontScaling={false}>Save Lineup ({count})</Text>
            )}
          </TouchableOpacity>
        </View>
      </View>
    </Modal>
  );
}

const styles = StyleSheet.create({
  row: {
    flexDirection: 'row', alignItems: 'center', paddingHorizontal: spacing.md, paddingVertical: spacing.sm,
    borderBottomWidth: 1, borderBottomColor: colors.border.default,
  },
  who: { flex: 1, flexDirection: 'row', alignItems: 'center', gap: spacing.sm },
  name: { fontSize: 16, color: colors.text.primary },
  out: { color: colors.text.muted },
  pos: {
    width: 36, height: 32, borderRadius: radius.md, alignItems: 'center', justifyContent: 'center',
    backgroundColor: colors.bg.hover, borderWidth: 1, borderColor: colors.border.muted,
  },
  posGoalie: { backgroundColor: colors.subtle.purple, borderColor: colors.primary.purple },
  posText: { color: colors.text.primary, fontWeight: '700' },
  save: { backgroundColor: colors.primary.teal, borderRadius: radius.md, padding: spacing.md, alignItems: 'center', margin: spacing.md },
  saveText: { color: colors.bg.darkest, fontSize: 16, fontWeight: '600' },
});
