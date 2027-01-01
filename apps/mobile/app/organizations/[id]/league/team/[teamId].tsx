import { useCallback, useLayoutEffect, useMemo, useState } from 'react';
import { View, Text, ScrollView, TouchableOpacity, Alert, ActivityIndicator } from 'react-native';
import { useLocalSearchParams, useRouter, useNavigation, useFocusEffect } from 'expo-router';
import { Ionicons } from '@expo/vector-icons';
import { organizationService } from '@bhmhockey/api-client';
import type { LeagueTeamMemberDto, OrganizationMember } from '@bhmhockey/shared';
import { useLeagueStore } from '../../../../../stores/leagueStore';
import { useAuthStore } from '../../../../../stores/authStore';
import { Badge } from '../../../../../components';
import { PickerSheet, TeamChip, TeamFormModal, leagueStyles as s } from '../../../../../components/league';
import type { PickerItem } from '../../../../../components/league';
import { colors, spacing } from '../../../../../theme';
import { canRunTeam, fullName, isGoalie, isSkater } from '../../../../../utils/league';
import { afterDialogCloses } from '../../../../../utils/afterDialog';

type Picking = null | 'member' | 'captain' | 'alternate';

/** One team this season: its players, captain and alternate, and (for the commissioner) who has paid. */
export default function LeagueTeamScreen() {
  const { id, teamId } = useLocalSearchParams<{ id: string; teamId: string }>();
  const router = useRouter();
  const navigation = useNavigation();
  const userId = useAuthStore((st) => st.user?.id);
  const season = useLeagueStore((st) => (id ? st.currentSeason[id] : undefined));
  const store = useLeagueStore.getState();
  const team = season?.teams.find((t) => t.id === teamId);

  const [orgMembers, setOrgMembers] = useState<OrganizationMember[]>([]);
  const [picking, setPicking] = useState<Picking>(null);
  const [editing, setEditing] = useState(false);
  const [busy, setBusy] = useState(false);

  useLayoutEffect(() => {
    navigation.setOptions({ title: team?.name ?? 'Team' });
  }, [navigation, team?.name]);

  useFocusEffect(
    useCallback(() => {
      if (!id) return;
      if (season === undefined) store.fetchCurrentSeason(id);
      organizationService.getMembers(id).then(setOrgMembers).catch(() => setOrgMembers([]));
    }, [id])
  );

  const manage = !!season?.canManage;
  const runsTeam = !!season && !!team && canRunTeam(season, team, userId);

  const onTeamIds = useMemo(() => new Set(season?.teams.flatMap((t) => t.members.map((m) => m.userId)) ?? []), [season]);

  const pickerItems: PickerItem[] = useMemo(() => {
    if (!team) return [];
    if (picking === 'member') {
      return orgMembers
        .filter((m) => !onTeamIds.has(m.id))
        .map((m) => ({ id: m.id, title: fullName(m), subtitle: positionsText(m.positions as Record<string, string> | undefined) }));
    }
    if (picking === 'captain' || picking === 'alternate') {
      const other = picking === 'captain' ? team.alternateCaptain?.userId : team.captain?.userId;
      return team.members
        .filter((m) => m.userId !== other)
        .map((m) => ({ id: m.userId, title: fullName(m) }));
    }
    return [];
  }, [picking, team, orgMembers, onTeamIds]);

  const run = async (call: () => Promise<unknown>) => {
    setBusy(true);
    try {
      const done = await call();
      if (!done) Alert.alert('Error', useLeagueStore.getState().error ?? 'Something went wrong');
      return !!done;
    } finally { setBusy(false); }
  };

  if (!season || !team) {
    return (
      <View style={s.centered}>
        {season === undefined ? <ActivityIndicator color={colors.primary.teal} /> : <Text style={s.muted}>This team is not in the current season.</Text>}
      </View>
    );
  }

  const onPick = async (item: PickerItem) => {
    const what = picking;
    setPicking(null);
    if (what === 'member') await run(() => store.addMember(team.id, item.id));
    if (what === 'captain') await run(() => store.setCaptain(team.id, item.id));
    if (what === 'alternate') await run(() => store.setAlternateCaptain(team.id, item.id));
  };

  const memberActions = (m: LeagueTeamMemberDto) => {
    if (!manage) return;
    const buttons: { text: string; style?: 'cancel' | 'destructive'; onPress?: () => void }[] = [
      {
        text: m.seasonPaid ? 'Mark Unpaid' : 'Mark Paid',
        onPress: () => run(() => store.setSeasonPayment(team.id, m.userId, !m.seasonPaid)),
      },
    ];
    if (!m.isCaptain) buttons.push({ text: 'Make Captain', onPress: () => run(() => store.setCaptain(team.id, m.userId)) });
    if (!m.isAlternateCaptain && !m.isCaptain) buttons.push({ text: 'Make Alternate', onPress: () => run(() => store.setAlternateCaptain(team.id, m.userId)) });
    buttons.push({
      text: 'Remove from Team',
      style: 'destructive',
      onPress: () => Alert.alert('Remove Player', `Take ${fullName(m)} off ${team.name}?`, [
        { text: 'Cancel', style: 'cancel' },
        { text: 'Remove', style: 'destructive', onPress: () => run(() => store.removeMember(team.id, m.userId)) },
      ]),
    });
    buttons.push({ text: 'Cancel', style: 'cancel' });
    Alert.alert(fullName(m), undefined, buttons);
  };

  const onDelete = () => {
    Alert.alert('Remove Team', `Remove ${team.name} from ${season.name}? A team that is on the schedule can't be removed.`, [
      { text: 'Cancel', style: 'cancel' },
      {
        text: 'Remove',
        style: 'destructive',
        onPress: () => afterDialogCloses(async () => { if (await run(() => store.deleteTeam(team.id))) router.back(); }),
      },
    ]);
  };

  const paid = team.members.filter((m) => m.seasonPaid === true).length;

  return (
    <ScrollView style={s.screen} contentContainerStyle={s.content}>
      <View style={[s.card, { borderLeftWidth: 4, borderLeftColor: team.color }]}>
        <View style={[s.row, { justifyContent: 'space-between' }]}>
          <TeamChip name={team.name} color={team.color} />
          {busy && <ActivityIndicator color={colors.primary.teal} />}
        </View>
        <RoleRow
          label="Captain"
          person={team.captain ? fullName(team.captain) : null}
          canChange={manage}
          onChange={() => setPicking('captain')}
          onClear={team.captain ? () => run(() => store.setCaptain(team.id, null)) : undefined}
        />
        <RoleRow
          label="Alternate"
          person={team.alternateCaptain ? fullName(team.alternateCaptain) : null}
          canChange={runsTeam}
          onChange={() => setPicking('alternate')}
          onClear={team.alternateCaptain ? () => run(() => store.setAlternateCaptain(team.id, null)) : undefined}
        />
        {manage && (
          <Text style={[s.muted, { marginTop: spacing.sm }]} allowFontScaling={false}>
            {paid}/{team.members.length} paid for the season. Tap a player to mark them.
          </Text>
        )}
      </View>

      <Text style={s.sectionLabel} allowFontScaling={false}>Players ({team.members.length})</Text>
      <View style={s.card}>
        {team.members.length === 0 && <Text style={s.muted} allowFontScaling={false}>No players yet.</Text>}
        {team.members.map((m, i) => (
          <TouchableOpacity
            key={m.userId}
            disabled={!manage}
            onPress={() => memberActions(m)}
            style={[s.row, { paddingVertical: spacing.sm }, i > 0 && { borderTopWidth: 1, borderTopColor: colors.border.default }]}
          >
            <View style={{ flex: 1 }}>
              <View style={[s.row, { flexWrap: 'wrap' }]}>
                <Text style={[s.body, { color: colors.text.primary }]} allowFontScaling={false}>{fullName(m)}</Text>
                {m.isCaptain && <Badge variant="teal">C</Badge>}
                {m.isAlternateCaptain && <Badge variant="teal">A</Badge>}
                {m.userId === userId && <Text style={s.muted} allowFontScaling={false}>(You)</Text>}
              </View>
              <Text style={s.muted} allowFontScaling={false}>{positionsText(m.positions)}</Text>
            </View>
            {m.seasonPaid === true && <Badge variant="green">Paid</Badge>}
            {m.seasonPaid === false && <Badge variant="error">Unpaid</Badge>}
            {manage && <Ionicons name="ellipsis-horizontal" size={18} color={colors.text.muted} />}
          </TouchableOpacity>
        ))}
      </View>

      {manage && (
        <>
          <TouchableOpacity style={s.secondaryButton} onPress={() => setPicking('member')}>
            <Ionicons name="person-add-outline" size={20} color={colors.text.secondary} />
            <Text style={s.secondaryButtonText} allowFontScaling={false}>Add Player</Text>
          </TouchableOpacity>
          <TouchableOpacity style={s.secondaryButton} onPress={() => setEditing(true)}>
            <Ionicons name="color-palette-outline" size={20} color={colors.text.secondary} />
            <Text style={s.secondaryButtonText} allowFontScaling={false}>Edit Name and Color</Text>
          </TouchableOpacity>
          <TouchableOpacity style={s.dangerButton} onPress={onDelete}>
            <Text style={s.dangerButtonText} allowFontScaling={false}>Remove Team</Text>
          </TouchableOpacity>
        </>
      )}

      <PickerSheet
        visible={picking !== null}
        title={picking === 'member' ? `Add to ${team.name}` : picking === 'captain' ? 'Choose Captain' : 'Choose Alternate'}
        hint={picking === 'member'
          ? 'Members of the organization who are not on a team this season.'
          : 'The captain and alternate come from the team. The alternate can do everything the captain can.'}
        items={pickerItems}
        emptyText={picking === 'member' ? 'Every member is already on a team' : 'Add players to the team first'}
        onPick={onPick}
        onClose={() => setPicking(null)}
      />

      <TeamFormModal
        visible={editing}
        title="Edit Team"
        saveLabel="Save"
        initialName={team.name}
        initialColor={team.color}
        onClose={() => setEditing(false)}
        onSave={(name, color) => run(() => store.updateTeam(team.id, { name, color }))}
      />
    </ScrollView>
  );
}

function RoleRow({ label, person, canChange, onChange, onClear }: {
  label: string; person: string | null; canChange: boolean; onChange: () => void; onClear?: () => void;
}) {
  return (
    <View style={[s.row, { marginTop: spacing.md }]}>
      <Text style={[s.muted, { width: 80 }]} allowFontScaling={false}>{label}</Text>
      <Text style={[s.body, { flex: 1, color: person ? colors.text.primary : colors.text.muted }]} allowFontScaling={false}>
        {person ?? 'Not set'}
      </Text>
      {canChange && (
        <>
          {onClear && (
            <TouchableOpacity onPress={onClear} hitSlop={{ top: 8, bottom: 8, left: 8, right: 8 }}>
              <Text style={[s.linkText, { color: colors.text.muted }]} allowFontScaling={false}>Clear</Text>
            </TouchableOpacity>
          )}
          <TouchableOpacity onPress={onChange} hitSlop={{ top: 8, bottom: 8, left: 8, right: 8 }}>
            <Text style={s.linkText} allowFontScaling={false}>{person ? 'Change' : 'Set'}</Text>
          </TouchableOpacity>
        </>
      )}
    </View>
  );
}

function positionsText(positions: Record<string, string> | null | undefined): string {
  const parts: string[] = [];
  if (isSkater(positions)) parts.push('Skater');
  if (isGoalie(positions)) parts.push('Goalie');
  return parts.join(' · ') || 'No position set';
}

/** A failure while drawing this screen shows an error with Try Again, not a blank screen. */
export { LeagueErrorBoundary as ErrorBoundary } from '../../../../../components/league';
