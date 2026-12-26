import { useMemo, useState, type ReactNode } from 'react';
import {
  Modal,
  View,
  Text,
  TextInput,
  TouchableOpacity,
  FlatList,
  StyleSheet,
  KeyboardAvoidingView,
  Platform,
} from 'react-native';
import { useSafeAreaInsets } from 'react-native-safe-area-context';
import { colors, spacing, radius } from '../../theme';

export interface PickerItem {
  id: string;
  title: string;
  subtitle?: string;
  right?: ReactNode;
}

interface PickerSheetProps {
  visible: boolean;
  title: string;
  hint?: string;
  items: PickerItem[];
  onPick: (item: PickerItem) => void;
  onClose: () => void;
  emptyText?: string;
  /** Shows a search box that filters by title. */
  searchable?: boolean;
}

/** A bottom sheet to pick one person (or anything) from a list. */
export function PickerSheet({ visible, title, hint, items, onPick, onClose, emptyText = 'Nobody to choose', searchable = true }: PickerSheetProps) {
  const insets = useSafeAreaInsets();
  const [query, setQuery] = useState('');
  const shown = useMemo(() => {
    const q = query.trim().toLowerCase();
    return q ? items.filter((i) => i.title.toLowerCase().includes(q)) : items;
  }, [items, query]);

  const close = () => { setQuery(''); onClose(); };

  return (
    <Modal visible={visible} transparent animationType="slide" onRequestClose={close}>
      <KeyboardAvoidingView style={styles.overlay} behavior={Platform.OS === 'ios' ? 'padding' : undefined}>
        <View style={[styles.sheet, { paddingBottom: Math.max(insets.bottom, spacing.md) }]}>
          <View style={styles.header}>
            <Text style={styles.title} allowFontScaling={false}>{title}</Text>
            <TouchableOpacity onPress={close} hitSlop={{ top: 10, bottom: 10, left: 10, right: 10 }}>
              <Text style={styles.done} allowFontScaling={false}>Close</Text>
            </TouchableOpacity>
          </View>
          {hint ? <Text style={styles.hint} allowFontScaling={false}>{hint}</Text> : null}
          {searchable && (
            <TextInput
              style={styles.search}
              value={query}
              onChangeText={setQuery}
              placeholder="Search"
              placeholderTextColor={colors.text.muted}
              autoCorrect={false}
              allowFontScaling={false}
            />
          )}
          <FlatList
            data={shown}
            keyExtractor={(i) => i.id}
            keyboardShouldPersistTaps="handled"
            style={styles.list}
            ListEmptyComponent={<Text style={styles.empty} allowFontScaling={false}>{emptyText}</Text>}
            renderItem={({ item }) => (
              <TouchableOpacity style={styles.row} onPress={() => { setQuery(''); onPick(item); }}>
                <View style={{ flex: 1 }}>
                  <Text style={styles.rowTitle} allowFontScaling={false}>{item.title}</Text>
                  {item.subtitle ? <Text style={styles.rowSubtitle} allowFontScaling={false}>{item.subtitle}</Text> : null}
                </View>
                {item.right}
              </TouchableOpacity>
            )}
          />
        </View>
      </KeyboardAvoidingView>
    </Modal>
  );
}

export const sheetStyles = StyleSheet.create({
  overlay: { flex: 1, backgroundColor: colors.overlay, justifyContent: 'flex-end' },
  sheet: {
    backgroundColor: colors.bg.dark,
    borderTopLeftRadius: radius.xl,
    borderTopRightRadius: radius.xl,
    borderWidth: 1,
    borderColor: colors.border.default,
    borderBottomWidth: 0,
    maxHeight: '85%',
  },
  header: {
    flexDirection: 'row',
    justifyContent: 'space-between',
    alignItems: 'center',
    padding: spacing.md,
    borderBottomWidth: 1,
    borderBottomColor: colors.border.default,
  },
  title: { fontSize: 18, fontWeight: '600', color: colors.text.primary, flex: 1 },
  done: { fontSize: 16, fontWeight: '600', color: colors.primary.teal },
  hint: { fontSize: 13, color: colors.text.muted, paddingHorizontal: spacing.md, paddingTop: spacing.sm },
});

const styles = StyleSheet.create({
  ...sheetStyles,
  search: {
    backgroundColor: colors.bg.elevated,
    borderRadius: radius.md,
    borderWidth: 1,
    borderColor: colors.border.default,
    color: colors.text.primary,
    fontSize: 15,
    padding: spacing.sm,
    margin: spacing.md,
    marginBottom: 0,
  },
  list: { marginTop: spacing.sm },
  row: {
    flexDirection: 'row',
    alignItems: 'center',
    paddingVertical: spacing.md,
    paddingHorizontal: spacing.md,
    borderBottomWidth: 1,
    borderBottomColor: colors.border.default,
    gap: spacing.sm,
  },
  rowTitle: { fontSize: 16, color: colors.text.primary },
  rowSubtitle: { fontSize: 13, color: colors.text.muted, marginTop: 2 },
  empty: { color: colors.text.muted, fontStyle: 'italic', padding: spacing.md },
});
