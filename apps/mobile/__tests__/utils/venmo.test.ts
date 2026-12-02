jest.mock('react-native', () => ({ Linking: { openURL: jest.fn() }, Alert: { alert: jest.fn() } }));

import { buildVenmoPaymentUrl, buildVenmoWebUrl, cleanVenmoHandle } from '../../utils/venmo';

describe('Venmo links', () => {
  it('builds the same link as before for an ordinary handle', () => {
    expect(buildVenmoPaymentUrl('jane-doe_7', 20, 'Thursday Skate')).toBe(
      'venmo://paycharge?txn=pay&recipients=jane-doe_7&amount=20.00&note=Thursday%20Skate'
    );
    expect(buildVenmoWebUrl('jane-doe_7')).toBe('https://venmo.com/jane-doe_7');
  });

  it('drops a leading @ and surrounding spaces', () => {
    expect(cleanVenmoHandle('  @jane-doe ')).toBe('jane-doe');
    expect(buildVenmoPaymentUrl('@jane-doe', 5, 'x')).toContain('recipients=jane-doe&');
  });

  it('keeps a handle from adding or replacing parts of the payment link', () => {
    const url = buildVenmoPaymentUrl('jane&amount=999&recipients=mallory#', 20, 'Skate');

    // One recipient, one amount, one note: the handle stayed a single value
    expect(url.match(/[?&]recipients=/g)).toHaveLength(1);
    expect(url.match(/[?&]amount=/g)).toHaveLength(1);
    expect(url).toContain('&amount=20.00&note=Skate');
    expect(url).not.toContain('#');
  });

  it('keeps a handle from leaving venmo.com or adding a path or query', () => {
    const url = buildVenmoWebUrl('../evil?x=1#y');
    expect(url.startsWith('https://venmo.com/')).toBe(true);
    expect(url.slice('https://venmo.com/'.length)).not.toMatch(/[/?#]/);
  });
});
