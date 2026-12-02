import { Stack } from 'expo-router';
import { colors } from '../../theme';

// The root stack already draws this route's header (title and back button), so
// this stack must not draw a second one underneath it.
export default function SettingsLayout() {
  return (
    <Stack
      screenOptions={{
        headerShown: false,
        contentStyle: {
          backgroundColor: colors.bg.darkest,
        },
      }}
    >
      <Stack.Screen name="change-password" />
    </Stack>
  );
}
