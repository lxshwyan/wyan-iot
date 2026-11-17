import type { ReactNode } from 'react';

export interface NavigationItem {
  id: string;
  label: string;
  description: string;
  icon?: ReactNode;
  badge?: string;
}

export interface NavigationGroup {
  id: string;
  label: string;
  icon?: ReactNode;
  accent?: 'blue' | 'teal' | 'violet' | 'amber' | 'slate';
  items: readonly NavigationItem[];
}

export function validateNavigation(items: readonly NavigationItem[]): void {
  const ids = new Set<string>();

  for (const item of items) {
    if (!item.id.trim() || !item.label.trim()) {
      throw new Error('Navigation items require a non-empty id and label.');
    }

    if (ids.has(item.id)) {
      throw new Error(`Duplicate navigation id: ${item.id}`);
    }

    ids.add(item.id);
  }
}

export function validateNavigationGroups(groups: readonly NavigationGroup[]): void {
  const groupIds = new Set<string>();
  const items: NavigationItem[] = [];

  for (const group of groups) {
    if (!group.id.trim() || !group.label.trim()) {
      throw new Error('Navigation groups require a non-empty id and label.');
    }
    if (groupIds.has(group.id)) throw new Error(`Duplicate navigation group id: ${group.id}`);
    if (group.items.length === 0) throw new Error(`Navigation group must contain items: ${group.id}`);
    groupIds.add(group.id);
    items.push(...group.items);
  }

  validateNavigation(items);
}
