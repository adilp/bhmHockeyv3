import { useEffect, useState } from 'react';
import {
  Modal,
  View,
  Text,
  TextInput,
  TouchableOpacity,
  StyleSheet,
  ActivityIndicator,
  KeyboardAvoidingView,
  Platform,
} from 'react-native';
import { useSafeAreaInsets } from 'react-native-safe-area-context';
import { colors, spacing, radius } from '../../theme';
import { TEAM_COLOR_CHOICES, isHexColor } from '../../utils/league';
import { sheetStyles } from './PickerSheet';
import { TeamChip } from './TeamChip';

interface TeamFormModalProps {
  visible: boolean;
  title: string;
  initialName?: string;
  initialColor?: string;
  saveLabel: string;
  onSave: (name: string, color: string) => Promise<boolean>;
  onClose: () => void;
}

/** A team's name and jersey color. */
export function TeamFormModal({ visible, title, initialName = '', initialColor = TEAM_COLOR_CHOICES[6], saveLabel, onSave, onClose }: TeamFormModalProps) {
  const insets = useSafeAreaInsets();
  const [name, setName] = useState(initialName);
  const [color, setColor] = useState(initialColor);
  const [hex, setHex] = useState(initialColor);
  const [saving, setSaving] = useState(false);

  useEffect(() => {
    if (visible) { setName(initialName); setColor(initialColor); setHex(initialColor); }
  }, [visible, initialName, initialColor]);

  const pick = (c: string) => { setColor(c); setHex(c); };
  const typeHex = (v: string) => {
    const t = v.startsWith('#') ? v : `#${v}`;
    setHex(t.toUpperCase());
    if (isHexColor(t)) setColor(t.toUpperCase());
  };

  const canSave = name.trim().length > 0 && isHexColor(color) && !saving;

  const save = async () => {
    if (!canSave) return;
    setSaving(true);
    try {
      if (await onSave(name.trim(), color)) onClose();
    } finally {
      setSaving(false);
    }
  };

  return (
    <Modal visible={visible} transparent animationType="slide" onRequestClose={onClose}>
      <KeyboardAvoidingView style={sheetStyles.overlay} behavior={Platform.OS === 'ios' ? 'padding' : undefined}>
        <View style={[sheetStyles.sheet, { paddingBottom: Math.max(insets.bottom, spacing.md) }]}>
          <View style={sheetStyles.header}>
            <Text style={sheetStyles.title} allowFontScaling={false}>{title}</Text>
            <TouchableOpacity onPress={onClose}>
              <Text style={sheetStyles.done} allowFontScaling={false}>Cancel</Text>
            </TouchableOpacity>
          </View>
          <View style={styles.body}>
            <Text style={styles.label} allowFontScaling={false}>Team name</Text>
            <TextInput
              style={styles.input}
              value={name}
              onChangeText={setName}
              placeholder="Team name"
              placeholderTextColor={colors.text.muted}
              maxLength={50}
              allowFontScaling={false}
            />
            <Text style={styles.label} allowFontScaling={false}>Jersey color</Text>
            <View style={styles.swatches}>
              {TEAM_COLOR_CHOICES.map((c) => (
                <TouchableOpacity
                  key={c}
                  onPress={() => pick(c)}
                  style={[styles.swatch, { backgroundColor: c }, color.toUpperCase() === c && styles.swatchOn]}
                  accessibilityLabel={`Color ${c}`}
                />
              ))}
            </View>
            <View style={styles.hexRow}>
              <TextInput
                style={[styles.input, styles.hexInput]}
                value={hex}
                onChangeText={typeHex}
                autoCapitalize="characters"
                autoCorrect={false}
                maxLength={7}
                allowFontScaling={false}
              />
              <TeamChip name={name.trim() || 'Preview'} color={isHexColor(color) ? color : '#546E7A'} />
            </View>
            <TouchableOpacity style={[styles.save, !canSave && styles.disabled]} onPress={save} disabled={!canSave}>
              {saving ? <ActivityIndicator color={colors.bg.darkest} /> : <Text style={styles.saveText} allowFontScaling={false}>{saveLabel}</Text>}
            </TouchableOpacity>
          </View>
        </View>
      </KeyboardAvoidingView>
    </Modal>
  );
}

const styles = StyleSheet.create({
  body: { padding: spacing.md },
  label: {
    fontSize: 12, fontWeight: '600', color: colors.text.muted, textTransform: 'uppercase',
    letterSpacing: 0.5, marginBottom: spacing.xs, marginTop: spacing.sm,
  },
  input: {
    backgroundColor: colors.bg.elevated, borderRadius: radius.md, padding: spacing.md, fontSize: 15,
    borderWidth: 1, borderColor: colors.border.default, color: colors.text.primary,
  },
  swatches: { flexDirection: 'row', flexWrap: 'wrap', gap: spacing.sm, marginVertical: spacing.xs },
  swatch: { width: 36, height: 36, borderRadius: 18, borderWidth: 2, borderColor: colors.border.muted },
  swatchOn: { borderColor: colors.primary.teal, borderWidth: 3 },
  hexRow: { flexDirection: 'row', alignItems: 'center', gap: spacing.md, marginTop: spacing.sm },
  hexInput: { width: 120 },
  save: { backgroundColor: colors.primary.teal, borderRadius: radius.md, padding: spacing.md, alignItems: 'center', marginTop: spacing.lg },
  disabled: { opacity: 0.5 },
  saveText: { color: colors.bg.darkest, fontSize: 16, fontWeight: '600' },
});
