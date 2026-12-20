// Plausible mock data for the prototype. One consistent fixture set:
// counts shown anywhere in the UI should be derivable from here.

export type Role = 'owner' | 'admin' | 'moderator' | 'player';
export type ServerState = 'running' | 'stopped' | 'crashed' | 'starting' | 'unavailable' | 'unknown';
export type IconKind = 'grass' | 'island' | 'creative' | 'stone' | 'nether' | 'snow';

export interface Machine {
  id: string; name: string; kind: 'linux' | 'cloud' | 'windows'; os: string; online: boolean; mine: boolean;
  lastSeen?: string; cpu: number; memUsed: number; memTotal: number; diskUsed: number; diskTotal: number;
  uptime: string; owner: string; version: string; outdated?: boolean; usualHours?: string; canWake?: boolean;
}
export interface Server {
  id: string; name: string; icon: IconKind; machine: string; type: 'Fabric' | 'Paper' | 'Vanilla'; version: string;
  state: ServerState; players: number; max: number; address: string; bedrockAddress?: string; bedrockPort?: string; myRole: Role;
  owner: string; uptime?: string; speed: 'Smooth' | 'Slow' | 'Struggling'; memGb: number; bedrock: boolean;
  usualHours?: string; members: number; connection: 'playit' | 'port' | 'lan' | 'direct';
}

/** Who is using the app, per role (the prototype's role switcher picks one). */
export const personas: Record<Role | 'new', { name: string; java: string; bedrock: string; email: string; color: string }> = {
  owner: { name: 'Jordan', java: 'Jordan_Builds', bedrock: 'JordanBuilds', email: 'jordan@example.com', color: '#f7a400' },
  admin: { name: 'Pi', java: 'Pi_Crafter', bedrock: 'Pi3141', email: 'pi.player@outlook.com', color: '#d75f27' },
  moderator: { name: 'Steve', java: 'Steve_K', bedrock: 'SteveK', email: 'steve.k@outlook.com', color: '#4291a9' },
  player: { name: 'Mossy', java: 'MossyMiner', bedrock: 'MossyMiner', email: 'mossy@outlook.com', color: '#7851b4' },
  new: { name: 'Alex', java: 'Alex_99', bedrock: 'Alex99', email: 'alex99@outlook.com', color: '#6ea93c' },
};
/** Default identity (owner). Screens that depend on role use personas[role]. */
export const me = personas.owner;

export const machines: Machine[] = [
  { id: 'jordan-pc', name: 'Jordan’s PC', kind: 'windows', os: 'Windows 11', online: true, mine: true, cpu: 23, memUsed: 11.2, memTotal: 32, diskUsed: 412, diskTotal: 1000, uptime: '18 days', owner: 'Jordan', version: '6.0.0' },
  { id: 'oracle', name: 'Oracle Cloud', kind: 'cloud', os: 'Ubuntu 24.04 · ARM', online: true, mine: true, cpu: 41, memUsed: 6.1, memTotal: 24, diskUsed: 38, diskTotal: 200, uptime: '6 days', owner: 'Jordan', version: '5.9.2', outdated: true },
  { id: 'laptop', name: 'Jordan’s laptop', kind: 'windows', os: 'Windows 11', online: false, mine: true, lastSeen: 'Dec 17, 6:10 pm', cpu: 0, memUsed: 0, memTotal: 16, diskUsed: 310, diskTotal: 512, uptime: '—', owner: 'Jordan', version: '6.0.0', canWake: true },
  { id: 'sams-pc', name: 'Sam’s PC', kind: 'windows', os: 'Windows 11', online: false, mine: false, lastSeen: '4:48 pm', cpu: 0, memUsed: 0, memTotal: 16, diskUsed: 640, diskTotal: 1000, uptime: '—', owner: 'Sam', version: '6.0.0', usualHours: '4 pm – 11 pm' },
];

export const servers: Server[] = [
  { id: 'maple', name: 'Maple Valley SMP', icon: 'grass', machine: 'jordan-pc', type: 'Fabric', version: '26.3', state: 'running', players: 3, max: 20, address: 'maple-valley.joinmc.link', bedrockAddress: 'maple-valley-br.playit.gg', bedrockPort: '31337', myRole: 'owner', owner: 'Jordan', uptime: '3 h 48 min', speed: 'Smooth', memGb: 8, bedrock: true, members: 7, connection: 'playit' },
  { id: 'sky', name: 'Skyblock with friends', icon: 'island', machine: 'oracle', type: 'Paper', version: '26.3', state: 'running', players: 2, max: 8, address: 'quiet-fern.joinmc.link', myRole: 'owner', owner: 'Jordan', uptime: '6 days', speed: 'Smooth', memGb: 4, bedrock: false, members: 3, connection: 'playit' },
  { id: 'lab', name: 'Creative Lab', icon: 'creative', machine: 'jordan-pc', type: 'Fabric', version: '26.3', state: 'running', players: 0, max: 10, address: 'jordan-home.example.net:25566', myRole: 'owner', owner: 'Jordan', uptime: '18 days', speed: 'Smooth', memGb: 4, bedrock: false, members: 3, connection: 'port' },
  { id: 'sam', name: 'Sam’s Survival', icon: 'stone', machine: 'sams-pc', type: 'Vanilla', version: '26.3', state: 'unavailable', players: 0, max: 6, address: 'brisk-otter.joinmc.link', myRole: 'player', owner: 'Sam', speed: 'Smooth', memGb: 4, bedrock: true, usualHours: '4 pm – 11 pm', members: 3, connection: 'playit' },
];

export interface Player {
  name: string; role: Role | 'pending' | 'builder'; online: boolean; server?: string; servers: string[]; playtime: string; lastSeen: string;
  joinedVia: string; edition: 'Java' | 'Bedrock'; color: string; deaths: number; distanceKm: number; firstJoined: string;
}
/** Members of Maple Valley SMP (7) plus Skyblock (3: Jordan_Builds, Steve_K, LunaBlocks). */
export const players: Player[] = [
  { name: 'Jordan_Builds', role: 'owner', online: true, server: 'maple', servers: ['maple', 'sky', 'lab'], playtime: '212 h', lastSeen: 'Now', joinedVia: 'Created the server', edition: 'Java', color: '#f7a400', deaths: 41, distanceKm: 380, firstJoined: 'Nov 3' },
  { name: 'Pi_Crafter', role: 'admin', online: true, server: 'maple', servers: ['maple', 'lab'], playtime: '187 h', lastSeen: 'Now', joinedVia: 'Imported operator', edition: 'Java', color: '#d75f27', deaths: 63, distanceKm: 296, firstJoined: 'Nov 3' },
  { name: 'MossyMiner', role: 'player', online: true, server: 'maple', servers: ['maple', 'lab', 'sam'], playtime: '54 h', lastSeen: 'Now', joinedVia: 'Invite 7QK-M2D (expired)', edition: 'Java', color: '#7851b4', deaths: 12, distanceKm: 88, firstJoined: 'Nov 29' },
  { name: 'Steve_K', role: 'moderator', online: true, server: 'sky', servers: ['maple', 'sky'], playtime: '96 h', lastSeen: 'Now', joinedVia: 'Invite by name', edition: 'Java', color: '#4291a9', deaths: 25, distanceKm: 150, firstJoined: 'Nov 12' },
  { name: 'LunaBlocks', role: 'player', online: true, server: 'sky', servers: ['maple', 'sky'], playtime: '31 h', lastSeen: 'Now', joinedVia: 'Invite 2PX-H8R (expired)', edition: 'Bedrock', color: '#ee864a', deaths: 7, distanceKm: 40, firstJoined: 'Dec 2' },
  { name: 'TorchBearer', role: 'builder', online: false, servers: ['maple'], playtime: '12 h', lastSeen: 'Yesterday', joinedVia: 'Invite by name (Jordan)', edition: 'Java', color: '#6ea93c', deaths: 3, distanceKm: 19, firstJoined: 'Dec 10' },
  { name: 'old_friend_99', role: 'pending', online: false, servers: ['maple'], playtime: '3 h', lastSeen: 'Nov 20', joinedVia: 'Imported allowed player', edition: 'Java', color: '#9a958c', deaths: 1, distanceKm: 4, firstJoined: 'Oct 28' },
];
export const membersOf = (sid: string) => players.filter((p) => p.servers.includes(sid));

export const activity = [
  { t: '1 h ago', who: 'MossyMiner', text: 'found diamonds', kind: 'member', server: 'maple' },
  { t: '4 h ago', who: 'Pi_Crafter', text: 'restarted the server (“lag after the update”)', kind: 'restart', server: 'maple' },
  { t: 'This morning', who: 'McManager', text: 'backed up the world (6.8 GB) and copied it to External drive', kind: 'backup', server: 'maple' },
  { t: 'Yesterday', who: 'Steve_K', text: 'muted TorchBearer for 1 hour', kind: 'mod', server: 'maple' },
  { t: 'Yesterday', who: 'Jordan_Builds', text: 'approved 2 mod updates', kind: 'update', server: 'maple' },
];
/** Across all servers (Home › Lately). */
export const lately = [
  { t: '12 min ago', who: 'Steve_K', text: 'made invite link 9HC-T4M for Skyblock with friends', kind: 'member', server: 'sky' },
  { t: '4 h ago', who: 'Pi_Crafter', text: 'restarted Maple Valley SMP (“lag after the update”)', kind: 'restart', server: 'maple' },
  { t: '5 h ago', who: 'McManager', text: 'stopped Sam’s Survival safely before Sam’s PC went to sleep', kind: 'sleep', server: 'sam' },
  { t: 'This morning', who: 'McManager', text: 'backed up Maple Valley SMP (6.8 GB)', kind: 'backup', server: 'maple' },
  { t: 'Yesterday', who: 'MossyMiner', text: 'built a sky bridge in Creative Lab', kind: 'member', server: 'lab' },
];

export const notifications = [
  { id: 'n3', kind: 'member', server: 'sky', title: 'Steve_K made an invite link for Skyblock with friends', body: 'Invite 9HC-T4M · 5 uses · expires in 48 h', t: '12 min ago', unread: false },
  { id: 'n1', kind: 'update', server: 'maple', title: '3 mod updates are ready', body: 'They passed a test start in 41 s with no errors.', t: '18 min ago', action: 'Review', unread: true },
  { id: 'n2', kind: 'host', server: 'sky', title: 'McManager on Oracle Cloud is out of date', body: 'Version 5.9.2. Updating takes about 2 minutes.', t: '1 h ago', action: 'Update', unread: true },
  { id: 'n4', kind: 'backup', server: 'lab', title: 'Backup finished', body: 'Creative Lab · 1.2 GB · copied to External drive', t: 'This morning', unread: false },
  { id: 'n5', kind: 'offline', server: 'sam', title: 'Sam’s PC went offline', body: 'Sam’s Survival stopped safely first.', t: '5 h ago', unread: false },
  { id: 'n6', kind: 'follow', server: 'maple', title: 'MossyMiner came online', body: 'Maple Valley SMP', t: 'Yesterday', unread: false },
];

export const mods = [
  { name: 'Fabric API', v: '0.165.2', side: 'Both', update: '0.165.4', color: '#c9a66b' },
  { name: 'Lithium', v: '0.26.3', side: 'Server', update: '0.26.4', color: '#5aa36b', pack: true },
  { name: 'FerriteCore', v: '9.0.0', side: 'Server', color: '#b0723f', pack: true },
  { name: 'C2ME', v: '0.4.2', side: 'Server', update: '0.4.3', color: '#4c86c6', pack: true },
  { name: 'spark', v: '1.10.187', side: 'Server', color: '#e6a23c', pack: true },
  { name: 'Ledger', v: '1.3.25', side: 'Server', color: '#7d6bc2' },
  { name: 'Mob Volume', v: '1.0.0', side: 'Both', color: '#c0577a' },
  { name: 'Chunky', v: '1.5.66', side: 'Server', color: '#6f9a3a' },
  { name: 'Geyser', v: '2.12.1', side: 'Server', color: '#3aa3a3', bedrock: true },
  { name: 'Floodgate', v: '2.2.7', side: 'Server', color: '#3a7fa3', bedrock: true },
];

export const backups = [
  { t: 'Today, 4:00 am', size: '6.8 GB', kind: 'Automatic', copied: 'External drive' },
  { t: 'Yesterday, 4:00 pm', size: '6.7 GB', kind: 'Automatic', copied: 'External drive' },
  { t: 'Yesterday, 11:12 am', size: '6.7 GB', kind: 'Before update', copied: '—' },
  { t: 'Dec 17, 4:00 am', size: '6.6 GB', kind: 'Automatic', copied: 'External drive' },
  { t: 'Dec 16, 9:30 pm', size: '6.6 GB', kind: 'Manual', copied: 'External drive' },
  { t: 'Dec 15, 4:00 am', size: '6.5 GB', kind: 'Automatic', copied: 'External drive' },
];

export const invites = [
  { code: '4F7-Q2K', kind: 'Link', by: 'Jordan', role: 'Player', uses: '3 of 5 left', expires: 'in 6 h', at: 'Dec 20, 3:50 am', server: 'maple' },
  { code: '8KD-W3P', kind: 'Personal', by: 'Jordan', role: 'Player', uses: 'For Ender_Wren', expires: 'in 41 h', at: 'Dec 21, 5:40 pm', server: 'maple' },
  { code: '9HC-T4M', kind: 'Link', by: 'Steve_K', role: 'Player', uses: '5 of 5 left', expires: 'in 48 h', at: 'Dec 21, 9:38 pm', server: 'sky' },
];

export const roles = [
  { id: 'owner', name: 'Owner', color: '#e0a100', members: 1, preset: true, summary: 'Everything, including deleting and moving the server.' },
  { id: 'admin', name: 'Admin', color: '#e0701e', members: 1, preset: true, summary: 'Everything but deleting, moving and privacy' },
  { id: 'moderator', name: 'Moderator', color: '#7851b4', members: 1, preset: true, summary: 'Kick, mute, 7-day bans, chat and history' },
  { id: 'builder', name: 'Builder', color: '#2f8f9d', members: 1, preset: false, summary: 'Creative world and game rules' },
  { id: 'player', name: 'Player', color: '#5b9a32', members: 2, preset: true, summary: 'Play, stats, members and the live map' },
];

export const launchers = [
  { id: 'official', name: 'Minecraft Launcher', cap: 'One click', found: true },
  { id: 'prism', name: 'Prism Launcher', cap: 'One click', found: true },
  { id: 'modrinth', name: 'Modrinth App', cap: 'One click', found: false },
  { id: 'curseforge', name: 'CurseForge', cap: 'Sets it up, you press Play', found: false },
  { id: 'lunar', name: 'Lunar Client', cap: 'Can’t add mods', found: true },
];

export const serverById = (id: string) => servers.find((s) => s.id === id) ?? servers[0];
export const machineById = (id: string) => machines.find((m) => m.id === id) ?? machines[0];
