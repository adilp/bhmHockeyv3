import { StyleSheet } from 'react-native';
import { colors, spacing, radius } from '../../theme';

/** Shared look of the league screens: same cards, labels and buttons as the org screens. */
export const leagueStyles = StyleSheet.create({
  screen: { flex: 1, backgroundColor: colors.bg.darkest },
  content: { padding: spacing.md, paddingBottom: spacing.xxl },
  centered: { flex: 1, justifyContent: 'center', alignItems: 'center', backgroundColor: colors.bg.darkest, padding: spacing.lg },
  card: {
    backgroundColor: colors.bg.dark,
    borderRadius: radius.lg,
    borderWidth: 1,
    borderColor: colors.border.default,
    padding: spacing.md,
    marginBottom: spacing.md,
  },
  sectionLabel: {
    fontSize: 13, fontWeight: '600', color: colors.text.muted, textTransform: 'uppercase',
    letterSpacing: 0.5, marginBottom: spacing.sm, marginTop: spacing.sm,
  },
  fieldLabel: {
    fontSize: 12, fontWeight: '600', color: colors.text.muted, textTransform: 'uppercase',
    letterSpacing: 0.5, marginBottom: spacing.xs, marginTop: spacing.md,
  },
  title: { fontSize: 20, fontWeight: '700', color: colors.text.primary },
  body: { fontSize: 15, color: colors.text.secondary, lineHeight: 21 },
  muted: { fontSize: 13, color: colors.text.muted },
  input: {
    backgroundColor: colors.bg.elevated, borderRadius: radius.md, padding: spacing.md, fontSize: 15,
    borderWidth: 1, borderColor: colors.border.default, color: colors.text.primary,
  },
  primaryButton: {
    backgroundColor: colors.primary.teal, borderRadius: radius.md, paddingVertical: spacing.md,
    alignItems: 'center', marginTop: spacing.md,
  },
  primaryButtonText: { color: colors.bg.darkest, fontSize: 16, fontWeight: '600' },
  secondaryButton: {
    backgroundColor: colors.bg.hover, borderRadius: radius.md, paddingVertical: spacing.md, alignItems: 'center',
    marginTop: spacing.sm, borderWidth: 1, borderColor: colors.border.default, flexDirection: 'row',
    justifyContent: 'center', gap: spacing.sm,
  },
  secondaryButtonText: { color: colors.text.secondary, fontSize: 16, fontWeight: '600' },
  dangerButton: {
    borderRadius: radius.md, paddingVertical: spacing.md, alignItems: 'center', marginTop: spacing.sm,
    borderWidth: 1, borderColor: colors.status.error,
  },
  dangerButtonText: { color: colors.status.error, fontSize: 16, fontWeight: '600' },
  disabled: { opacity: 0.5 },
  row: { flexDirection: 'row', alignItems: 'center', gap: spacing.sm },
  divider: { height: 1, backgroundColor: colors.border.default, marginVertical: spacing.sm },
  linkText: { color: colors.primary.teal, fontSize: 15, fontWeight: '600' },
});
