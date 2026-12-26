import { View, Text, StyleSheet } from 'react-native';
import { colors, spacing, radius } from '../../theme';
import { textColorOn } from '../../utils/league';

interface TeamChipProps {
  name: string;
  color: string;
  size?: 'small' | 'medium';
}

/** A league team's name on its own color. */
export function TeamChip({ name, color, size = 'medium' }: TeamChipProps) {
  return (
    <View style={[styles.chip, size === 'small' && styles.small, { backgroundColor: color, borderColor: color === '#FFFFFF' ? colors.border.muted : color }]}>
      <Text allowFontScaling={false} numberOfLines={1} style={[styles.text, size === 'small' && styles.smallText, { color: textColorOn(color) }]}>
        {name}
      </Text>
    </View>
  );
}

/** Just the color, as a dot. */
export function TeamDot({ color, size = 12 }: { color: string; size?: number }) {
  return <View style={{ width: size, height: size, borderRadius: size / 2, backgroundColor: color, borderWidth: 1, borderColor: colors.border.muted }} />;
}

const styles = StyleSheet.create({
  chip: {
    paddingHorizontal: spacing.sm,
    paddingVertical: spacing.xs,
    borderRadius: radius.round,
    borderWidth: 1,
    alignSelf: 'flex-start',
    maxWidth: 180,
  },
  small: { paddingHorizontal: 6, paddingVertical: 2 },
  text: { fontSize: 14, fontWeight: '700' },
  smallText: { fontSize: 12 },
});
