import { useState } from 'react';
import { View, Text, TouchableOpacity, ActivityIndicator } from 'react-native';
import { useRouter, type ErrorBoundaryProps } from 'expo-router';
import { leagueStyles as s } from './leagueStyles';
import { colors, spacing } from '../../theme';
import { leagueErrorDetail } from '../../utils/league';

/**
 * Shown in place of a league screen that failed while drawing, instead of a
 * blank screen: says so, shows the error (so it can be reported), and offers
 * to try again or go back. Each league route exports it as `ErrorBoundary`,
 * which Expo Router wraps around that route only.
 */
export function LeagueErrorBoundary({ error, retry }: ErrorBoundaryProps) {
  const router = useRouter();
  const [retrying, setRetrying] = useState(false);

  const onRetry = async () => {
    setRetrying(true);
    try { await retry(); } finally { setRetrying(false); }
  };

  return (
    <View style={s.centered}>
      <View style={[s.card, { alignSelf: 'stretch' }]}>
        <Text style={s.title} allowFontScaling={false}>Something went wrong</Text>
        <Text style={[s.body, { marginTop: spacing.sm }]} allowFontScaling={false}>
          This screen couldn't be shown. Nothing you saved is lost. Try again, or go back and reopen it.
        </Text>
        <Text style={[s.muted, { marginTop: spacing.sm }]} allowFontScaling={false} selectable>
          {leagueErrorDetail(error)}
        </Text>
      </View>
      <TouchableOpacity style={[s.primaryButton, { alignSelf: 'stretch' }]} onPress={onRetry} disabled={retrying}>
        {retrying ? <ActivityIndicator color={colors.bg.darkest} /> : (
          <Text style={s.primaryButtonText} allowFontScaling={false}>Try Again</Text>
        )}
      </TouchableOpacity>
      {router.canGoBack() && (
        <TouchableOpacity style={[s.secondaryButton, { alignSelf: 'stretch' }]} onPress={() => router.back()}>
          <Text style={s.secondaryButtonText} allowFontScaling={false}>Go Back</Text>
        </TouchableOpacity>
      )}
    </View>
  );
}
