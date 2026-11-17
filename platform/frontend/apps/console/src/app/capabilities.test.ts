import { describe, expect, it } from 'vitest';
import { canVisitRoute, filterNavigation } from './capabilities';
import { navigation } from './navigation';
describe('effective navigation permissions', () => {
  it('fails closed for a missing permission snapshot', () => {
    expect(canVisitRoute([], 'devices')).toBe(false);
    expect(filterNavigation(navigation, []).flatMap((group) => group.items).map((item) => item.id)).toEqual(['settings', 'guide']);
  });
  it('does not turn a read grant into access management or control', () => {
    const permissions = [{ action: 'devices.read', resourceType: 'device' }];
    expect(canVisitRoute(permissions, 'devices')).toBe(true);
    expect(canVisitRoute(permissions, 'access')).toBe(false);
    expect(canVisitRoute(permissions, 'rules')).toBe(false);
  });
});
