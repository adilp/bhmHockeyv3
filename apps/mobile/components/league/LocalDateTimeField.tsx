import { useState } from 'react';
import { View, Text, TouchableOpacity, StyleSheet, Platform } from 'react-native';
import DateTimePicker from '@react-native-community/datetimepicker';
import { datePickerProps } from '../../utils/pickerTheme';
import { colors, spacing, radius } from '../../theme';
import { formatLocalDate, formatLocalTime, fromLocal, toLocalDate, toLocalTime } from '../../utils/league';

interface LocalDateTimeFieldProps {
  mode: 'date' | 'time';
  /** "2027-02-28" or "14:15"; '' when not picked yet. */
  value: string;
  onChange: (value: string) => void;
  placeholder?: string;
  style?: object;
}

/**
 * A date or time as the league writes it (Central wall clock), picked with the
 * native picker. The picker's own time zone is ignored: only the digits count.
 */
export function LocalDateTimeField({ mode, value, onChange, placeholder, style }: LocalDateTimeFieldProps) {
  const [open, setOpen] = useState(false);
  const shown = value ? (mode === 'date' ? formatLocalDate(value, true) : formatLocalTime(value)) : (placeholder ?? (mode === 'date' ? 'Pick a date' : 'Pick a time'));
  const pickerValue = mode === 'date' ? fromLocal(value) : fromLocal('', value || '19:00');

  return (
    <View style={style}>
      <TouchableOpacity style={styles.button} onPress={() => setOpen((o) => !o)}>
        <Text style={[styles.text, !value && styles.placeholder]} allowFontScaling={false}>{shown}</Text>
      </TouchableOpacity>
      {open && (
        <DateTimePicker
          {...datePickerProps}
          value={pickerValue}
          mode={mode}
          minuteInterval={mode === 'time' ? 5 : undefined}
          display={Platform.OS === 'ios' ? 'spinner' : 'default'}
          onChange={(event, d) => {
            if (Platform.OS !== 'ios') setOpen(false);
            if (event.type === 'dismissed' || !d) return;
            onChange(mode === 'date' ? toLocalDate(d) : toLocalTime(d));
          }}
        />
      )}
      {open && Platform.OS === 'ios' && (
        <TouchableOpacity onPress={() => setOpen(false)} style={styles.doneRow}>
          <Text style={styles.done} allowFontScaling={false}>Done</Text>
        </TouchableOpacity>
      )}
    </View>
  );
}

const styles = StyleSheet.create({
  button: {
    backgroundColor: colors.bg.elevated,
    borderRadius: radius.md,
    padding: spacing.md,
    borderWidth: 1,
    borderColor: colors.border.default,
  },
  text: { fontSize: 15, color: colors.text.primary },
  placeholder: { color: colors.text.muted },
  doneRow: { alignItems: 'flex-end', paddingVertical: spacing.xs },
  done: { color: colors.primary.teal, fontSize: 15, fontWeight: '600' },
});
