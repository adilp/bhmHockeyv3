import type { PaymentStatus } from '@bhmhockey/shared';
import type { BadgeVariant } from '../components/Badge';

export interface PaymentBadgeInfo {
  text: string;
  variant: BadgeVariant;
}

/**
 * Returns display text and Badge variant for a payment status.
 *
 * Usage with Badge component:
 *   const info = getPaymentBadgeInfo(status);
 *   <Badge variant={info.variant}>{info.text}</Badge>
 */
export function getPaymentBadgeInfo(status?: PaymentStatus | null): PaymentBadgeInfo {
  switch (status) {
    case 'Verified':
      return { text: 'Paid', variant: 'green' };
    case 'MarkedPaid':
      return { text: 'Awaiting', variant: 'warning' };
    case 'Pending':
    default:
      return { text: 'Unpaid', variant: 'error' };
  }
}

/**
 * Whether a waitlist row shows a payment badge.
 *
 * Organizers see one on every row, as before. Anyone else sees a badge only where
 * the server sent a payment status - which, for a viewer who does not manage the
 * event, is their own row. Other players' statuses are no longer sent to them, and
 * a missing status must not be drawn as "Unpaid".
 */
export function showsWaitlistPaymentBadge(
  canManage: boolean,
  status?: PaymentStatus | null
): boolean {
  return canManage || !!status;
}

/**
 * Same mapping, but addressed to the viewer about their OWN registration:
 * "Unpaid" becomes the action prompt "Send Payment". Organizer views of
 * other players keep getPaymentBadgeInfo's "Unpaid".
 */
export function getSelfPaymentBadgeInfo(status?: PaymentStatus | null): PaymentBadgeInfo {
  const info = getPaymentBadgeInfo(status);
  return info.text === 'Unpaid' ? { text: 'Send Payment', variant: 'error' } : info;
}
