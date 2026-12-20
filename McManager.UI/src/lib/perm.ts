import type { Role } from '../data/mock';

export type Perm =
  | 'control' | 'console.read' | 'console.send'
  | 'invite' | 'invite.high' | 'kick' | 'mute' | 'ban' | 'roles.change' | 'members.remove'
  | 'map.live' | 'map.rewind' | 'history' | 'chat'
  | 'backup' | 'restore' | 'world.switch' | 'prune' | 'gamerules'
  | 'mods' | 'updates' | 'upgrade'
  | 'settings' | 'connection' | 'roles.manage' | 'privacy' | 'danger';

const RANK: Record<Role, number> = { player: 0, moderator: 1, admin: 2, owner: 3 };

const MIN: Record<Perm, Role> = {
  control: 'admin', 'console.read': 'moderator', 'console.send': 'admin',
  invite: 'moderator', 'invite.high': 'admin', kick: 'moderator', mute: 'moderator', ban: 'moderator',
  'roles.change': 'admin', 'members.remove': 'admin',
  'map.live': 'player', 'map.rewind': 'moderator', history: 'moderator', chat: 'moderator',
  backup: 'admin', restore: 'admin', 'world.switch': 'admin', prune: 'admin', gamerules: 'admin',
  mods: 'admin', updates: 'admin', upgrade: 'admin',
  settings: 'admin', connection: 'admin', 'roles.manage': 'admin', privacy: 'owner', danger: 'owner',
};

export const can = (role: Role, p: Perm) => RANK[role] >= RANK[MIN[p]];
export const isStaff = (role: Role) => RANK[role] >= RANK.moderator;
export const roleLabel: Record<Role, string> = { owner: 'Owner', admin: 'Admin', moderator: 'Moderator', player: 'Player' };
