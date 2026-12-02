import {
  getPaymentBadgeInfo,
  getSelfPaymentBadgeInfo,
  showsWaitlistPaymentBadge,
} from '../../utils/payment';

describe('showsWaitlistPaymentBadge', () => {
  it('shows an organizer a badge on every row, with or without a status', () => {
    expect(showsWaitlistPaymentBadge(true, 'Verified')).toBe(true);
    expect(showsWaitlistPaymentBadge(true, 'MarkedPaid')).toBe(true);
    expect(showsWaitlistPaymentBadge(true, 'Pending')).toBe(true);
    expect(showsWaitlistPaymentBadge(true, null)).toBe(true);
    expect(showsWaitlistPaymentBadge(true, undefined)).toBe(true);
  });

  it('shows a player a badge only where the server sent a status (their own row)', () => {
    expect(showsWaitlistPaymentBadge(false, 'Pending')).toBe(true);
    expect(showsWaitlistPaymentBadge(false, 'MarkedPaid')).toBe(true);
    expect(showsWaitlistPaymentBadge(false, 'Verified')).toBe(true);
  });

  it("does not draw another player's withheld status as Unpaid", () => {
    // The server no longer sends other players' payment status to someone who does not
    // manage the event; the missing value must not fall through to the "Unpaid" default
    expect(showsWaitlistPaymentBadge(false, null)).toBe(false);
    expect(showsWaitlistPaymentBadge(false, undefined)).toBe(false);
    expect(getPaymentBadgeInfo(null).text).toBe('Unpaid');
  });
});

describe('payment badge text', () => {
  it('maps each status for the organizer view', () => {
    expect(getPaymentBadgeInfo('Verified')).toEqual({ text: 'Paid', variant: 'green' });
    expect(getPaymentBadgeInfo('MarkedPaid')).toEqual({ text: 'Awaiting', variant: 'warning' });
    expect(getPaymentBadgeInfo('Pending')).toEqual({ text: 'Unpaid', variant: 'error' });
  });

  it("turns the viewer's own unpaid status into a prompt", () => {
    expect(getSelfPaymentBadgeInfo('Pending')).toEqual({ text: 'Send Payment', variant: 'error' });
    expect(getSelfPaymentBadgeInfo('Verified')).toEqual({ text: 'Paid', variant: 'green' });
  });
});
