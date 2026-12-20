import {
  Button, Card, Chip, Description, Drawer, Input, Label, ListBox, Modal, NumberField, Select, Switch, TextField,
  ToggleButton, ToggleButtonGroup, Tooltip,
} from '@heroui/react';
import type { ReactNode } from 'react';
import { useId, useState } from 'react';
import { Check, Copy, Info, AlertTriangle, XCircle, CheckCircle2, Loader2 } from 'lucide-react';
import { useNav } from '../lib/router';
import type { ServerState } from '../data/mock';

export const cx = (...c: (string | false | null | undefined)[]) => c.filter(Boolean).join(' ');

/* ---------- Layout ---------- */

export function Panel({ title, action, children, className, pad = true, sub }: {
  title?: ReactNode; action?: ReactNode; children?: ReactNode; className?: string; pad?: boolean; sub?: ReactNode;
}) {
  return (
    <Card className={cx('gap-0 p-0 overflow-hidden', className)}>
      {(title || action) && (
        <div className="flex items-center justify-between gap-3 px-5 pt-4 pb-1 min-h-11">
          <div className="min-w-0">
            {title && <h2 className="text-sm font-semibold text-foreground">{title}</h2>}
            {sub && <p className="text-xs text-muted mt-0.5">{sub}</p>}
          </div>
          {action && <div className="flex items-center gap-1 shrink-0">{action}</div>}
        </div>
      )}
      <div className={cx(pad && 'px-5 pb-5 pt-3')}>{children}</div>
    </Card>
  );
}

export function PageHeader({ title, sub, actions, back }: { title: ReactNode; sub?: ReactNode; actions?: ReactNode; back?: ReactNode }) {
  return (
    <header className="flex flex-wrap items-end justify-between gap-4 mb-6">
      <div className="min-w-0">
        {back}
        <h1 className="text-2xl font-semibold tracking-tight text-foreground">{title}</h1>
        {sub && <p className="text-sm text-muted mt-1">{sub}</p>}
      </div>
      {actions && <div className="flex items-center gap-2">{actions}</div>}
    </header>
  );
}

/** A label/value row used in detail lists. */
export function KV({ k, v, mono }: { k: ReactNode; v: ReactNode; mono?: boolean }) {
  return (
    <div className="flex items-center justify-between gap-4 py-2.5 border-b border-border last:border-0 text-sm">
      <span className="text-muted">{k}</span>
      <span className={cx('text-foreground text-right', mono && 'font-mono text-[13px]')}>{v}</span>
    </div>
  );
}

export function SettingRow({ title, desc, children, disabledReason }: { title: ReactNode; desc?: ReactNode; children?: ReactNode; disabledReason?: string }) {
  return (
    <div className="flex items-center justify-between gap-6 py-3.5 border-b border-border last:border-0">
      <div className="min-w-0">
        <div className={cx('text-sm font-medium', disabledReason ? 'text-muted' : 'text-foreground')}>{title}</div>
        {desc && <div className="text-xs text-muted mt-0.5 max-w-prose">{desc}</div>}
        {disabledReason && <span className="sr-only">{disabledReason}</span>}
      </div>
      <div className={cx('shrink-0 flex items-center gap-2', disabledReason && 'opacity-60')} title={disabledReason}>{children}</div>
    </div>
  );
}

/* ---------- Status ---------- */

const STATE: Record<ServerState, { label: string; dot: string; color: 'success' | 'default' | 'danger' | 'warning' }> = {
  running: { label: 'Running', dot: 'bg-success', color: 'success' },
  stopped: { label: 'Stopped', dot: 'bg-muted', color: 'default' },
  crashed: { label: 'Crashed', dot: 'bg-danger', color: 'danger' },
  starting: { label: 'Starting', dot: 'bg-warning', color: 'warning' },
  unavailable: { label: 'Unavailable', dot: 'bg-muted', color: 'default' },
  unknown: { label: 'Unknown', dot: 'bg-muted', color: 'default' },
};

export function StateChip({ state, size = 'sm' }: { state: ServerState; size?: 'sm' | 'md' }) {
  const s = STATE[state];
  return (
    <Chip size={size} color={s.color} variant="soft" className="gap-1.5">
      <span className={cx('size-1.5 rounded-full', s.dot)} aria-hidden />
      {s.label}
    </Chip>
  );
}

export function Dot({ on, label }: { on: boolean; label?: string }) {
  return (
    <span className="inline-flex items-center gap-1.5 text-xs text-muted">
      <span className={cx('size-2 rounded-full', on ? 'bg-success' : 'bg-muted/50 border border-muted')} aria-hidden />
      {label ?? (on ? 'Online' : 'Offline')}
    </span>
  );
}

type Tone = 'info' | 'warning' | 'danger' | 'success';
const TONE: Record<Tone, { cls: string; Icon: typeof Info }> = {
  info: { cls: 'bg-default text-foreground border-border', Icon: Info },
  warning: { cls: 'bg-warning-soft text-warning-soft-foreground border-warning/30', Icon: AlertTriangle },
  danger: { cls: 'bg-danger-soft text-danger-soft-foreground border-danger/30', Icon: XCircle },
  success: { cls: 'bg-success-soft text-success-soft-foreground border-success/30', Icon: CheckCircle2 },
};

/** Inline banner/callout. Always icon + words, never colour alone. */
export function Callout({ tone = 'info', title, children, action, className }: {
  tone?: Tone; title?: ReactNode; children?: ReactNode; action?: ReactNode; className?: string;
}) {
  const t = TONE[tone];
  return (
    <div role={tone === 'danger' ? 'alert' : 'status'} className={cx('flex items-start gap-3 rounded-xl border px-4 py-3 text-sm', t.cls, className)}>
      <t.Icon className="size-4 mt-0.5 shrink-0" aria-hidden />
      <div className="min-w-0 flex-1">
        {title && <div className="font-medium">{title}</div>}
        {children && <div className={cx(title ? 'mt-0.5' : '', 'text-foreground/85')}>{children}</div>}
      </div>
      {action && <div className="shrink-0 flex items-center gap-2 -my-1">{action}</div>}
    </div>
  );
}

/* ---------- Inputs ---------- */

export function Sw({ label, desc, defaultOn, isDisabled, isSelected, onChange }: {
  label: ReactNode; desc?: ReactNode; defaultOn?: boolean; isDisabled?: boolean; isSelected?: boolean; onChange?: (v: boolean) => void; size?: 'sm' | 'md';
}) {
  const id = useId();
  return (
    <div className={cx('flex items-center justify-between gap-6', isDisabled && 'opacity-60')}>
      <div className="min-w-0">
        <div id={id + 'l'} className="text-sm font-medium text-foreground">{label}</div>
        {desc && <div id={id + 'd'} className="text-xs text-muted mt-0.5">{desc}</div>}
      </div>
      <Switch defaultSelected={defaultOn} isDisabled={isDisabled} isSelected={isSelected} onChange={onChange} aria-labelledby={id + 'l'} aria-describedby={desc ? id + 'd' : undefined} className="shrink-0">
        <Switch.Control><Switch.Thumb /></Switch.Control>
      </Switch>
    </div>
  );
}

/** Bare switch for use inside SettingRow. */
export function Toggle({ defaultOn, isDisabled, label, isSelected, onChange }: { defaultOn?: boolean; isDisabled?: boolean; label: string; isSelected?: boolean; onChange?: (v: boolean) => void }) {
  return (
    <Switch defaultSelected={defaultOn} isDisabled={isDisabled} isSelected={isSelected} onChange={onChange} aria-label={label}>
      <Switch.Control><Switch.Thumb /></Switch.Control>
    </Switch>
  );
}

export function Seg<T extends string>({ items, value, onChange, label, size = 'sm', full }: {
  items: { id: T; label: ReactNode }[]; value?: T; onChange?: (v: T) => void; label: string; size?: 'sm' | 'md'; full?: boolean;
}) {
  const [v, setV] = useState<T>(value ?? items[0].id);
  const cur = value ?? v;
  return (
    <ToggleButtonGroup
      aria-label={label} selectionMode="single" disallowEmptySelection size={size} fullWidth={full} className={cx('seg', size === 'md' && 'seg-md')}
      selectedKeys={new Set([cur])}
      onSelectionChange={(k) => { const n = [...k][0] as T; if (n) { setV(n); onChange?.(n); } }}
    >
      {items.map((it) => (
        <ToggleButton key={it.id} id={it.id}>{it.label}</ToggleButton>
      ))}
    </ToggleButtonGroup>
  );
}

export function Field({ label, placeholder, defaultValue, desc, type, className, mono, isRequired, isInvalid, error, isDisabled }: {
  label: string; placeholder?: string; defaultValue?: string; desc?: ReactNode; type?: string; className?: string; mono?: boolean; isRequired?: boolean; isInvalid?: boolean; error?: string; isDisabled?: boolean;
}) {
  return (
    <TextField className={cx('w-full', className)} defaultValue={defaultValue} type={type} isRequired={isRequired} isInvalid={isInvalid} isDisabled={isDisabled}>
      <Label>{label}</Label>
      <Input placeholder={placeholder} className={cx(mono && 'font-mono')} />
      {desc && <Description>{desc}</Description>}
      {isInvalid && error && <p className="text-xs text-danger mt-1">{error}</p>}
    </TextField>
  );
}

export function Sel({ label, items, defaultKey, className, ariaOnly, isDisabled, value, onChange }: {
  label: string; items: { id: string; label: ReactNode; text?: string }[]; defaultKey?: string; className?: string; ariaOnly?: boolean; isDisabled?: boolean;
  value?: string; onChange?: (v: string) => void;
}) {
  const ctl = value !== undefined ? { selectedKey: value, onSelectionChange: (k: unknown) => onChange?.(String(k)) } : { defaultSelectedKey: defaultKey ?? items[0]?.id };
  return (
    <Select className={cx(/(^| )w-/.test(className ?? '') ? 'shrink-0' : 'w-full', className)} {...ctl} aria-label={ariaOnly ? label : undefined} isDisabled={isDisabled}>
      {!ariaOnly && <Label>{label}</Label>}
      <Select.Trigger>
        <Select.Value />
        <Select.Indicator />
      </Select.Trigger>
      <Select.Popover>
        <ListBox>
          {items.map((it) => (
            <ListBox.Item key={it.id} id={it.id} textValue={it.text ?? String(it.label)}>
              {it.label}
              <ListBox.ItemIndicator />
            </ListBox.Item>
          ))}
        </ListBox>
      </Select.Popover>
    </Select>
  );
}

export function CopyField({ value, label, mono = true }: { value: string; label?: string; mono?: boolean }) {
  const [done, setDone] = useState(false);
  return (
    <div className="flex items-center gap-2 rounded-xl border border-border bg-default/50 pl-3 pr-1 py-1 min-w-0">
      {label && <span className="text-xs text-muted shrink-0">{label}</span>}
      <span className={cx('flex-1 truncate text-sm text-foreground', mono && 'font-mono text-[13px]')}>{value}</span>
      <Button size="sm" variant="ghost" isIconOnly aria-label={done ? 'Copied' : `Copy ${label ?? value}`}
        onPress={() => { navigator.clipboard?.writeText(value).catch(() => {}); setDone(true); setTimeout(() => setDone(false), 1500); }}>
        {done ? <Check className="size-4 text-success" /> : <Copy className="size-4" />}
      </Button>
    </div>
  );
}

/* ---------- Overlays (route-driven) ---------- */

export function Dlg({ title, icon, iconTone = 'default', children, footer, size = 'md', dismissable = true, className, wide, stack }: {
  title: ReactNode; icon?: ReactNode; iconTone?: 'default' | 'danger' | 'warning' | 'success' | 'accent'; children: ReactNode; footer?: ReactNode;
  size?: 'xs' | 'sm' | 'md' | 'lg' | 'cover'; dismissable?: boolean; className?: string; wide?: boolean; stack?: boolean;
}) {
  const { closeDialog } = useNav();
  const tone = {
    default: 'bg-default text-foreground', danger: 'bg-danger-soft text-danger', warning: 'bg-warning-soft text-warning-soft-foreground',
    success: 'bg-success-soft text-success', accent: 'bg-accent-soft text-accent-soft-foreground',
  }[iconTone];
  return (
    <Modal>
      <Modal.Backdrop isOpen onOpenChange={(o) => !o && closeDialog()} isDismissable={dismissable}>
        <Modal.Container size={wide ? 'lg' : size} scroll="inside">
          <Modal.Dialog className={className}>
            <Modal.CloseTrigger aria-label="Close" />
            <Modal.Header>
              {icon && <Modal.Icon className={tone}>{icon}</Modal.Icon>}
              <Modal.Heading className="text-base font-semibold">{title}</Modal.Heading>
            </Modal.Header>
            <Modal.Body className="text-sm text-foreground/90 space-y-4">{children}</Modal.Body>
            {footer && <Modal.Footer className={cx(stack && 'flex-col-reverse items-stretch [&>button]:w-full')}>{footer}</Modal.Footer>}
          </Modal.Dialog>
        </Modal.Container>
      </Modal.Backdrop>
    </Modal>
  );
}

export function Side({ title, children, footer, header, width = 'w-[480px]' }: {
  title: ReactNode; children: ReactNode; footer?: ReactNode; header?: ReactNode; width?: string;
}) {
  const { closeDialog } = useNav();
  return (
    <Drawer>
      <Drawer.Backdrop isOpen onOpenChange={(o) => !o && closeDialog()}>
        <Drawer.Content placement="right">
          <Drawer.Dialog className={cx('h-full max-w-[100vw]', width)}>
            <Drawer.CloseTrigger aria-label="Close" />
            <Drawer.Header>
              {header ?? <Drawer.Heading className="text-base font-semibold">{title}</Drawer.Heading>}
            </Drawer.Header>
            <Drawer.Body className="text-sm">{children}</Drawer.Body>
            {footer && <Drawer.Footer>{footer}</Drawer.Footer>}
          </Drawer.Dialog>
        </Drawer.Content>
      </Drawer.Backdrop>
    </Drawer>
  );
}

export function CloseBtn({ children = 'Cancel' }: { children?: ReactNode }) {
  return <Button slot="close" variant="tertiary">{children}</Button>;
}

/** Type-to-confirm input for irreversible actions. */
export function TypeToConfirm({ word, onValid }: { word: string; onValid: (ok: boolean) => void }) {
  return (
    <TextField className="w-full" onChange={(v) => onValid(v.trim() === word)}>
      <Label>Type <span className="font-semibold">{word}</span> to confirm</Label>
      <Input placeholder={word} autoComplete="off" />
    </TextField>
  );
}

/* ---------- Empty ---------- */

export function Empty({ icon, title, body, action }: { icon?: ReactNode; title: ReactNode; body?: ReactNode; action?: ReactNode }) {
  return (
    <div className="flex flex-col items-center justify-center text-center py-12 px-6">
      {icon && <div className="mb-3 text-muted">{icon}</div>}
      <div className="text-sm font-medium text-foreground">{title}</div>
      {body && <div className="text-sm text-muted mt-1 max-w-sm">{body}</div>}
      {action && <div className="mt-4">{action}</div>}
    </div>
  );
}

export function Steps({ items }: { items: { label: ReactNode; state: 'done' | 'active' | 'current' | 'todo' | 'error'; detail?: ReactNode }[] }) {
  return (
    <ol className="space-y-3">
      {items.map((it, i) => (
        <li key={i} className="flex items-start gap-3">
          <span className={cx('mt-0.5 size-5 shrink-0 rounded-full grid place-items-center text-[11px] font-semibold',
            it.state === 'done' && 'bg-success text-white',
            it.state === 'active' && 'text-accent',
            it.state === 'current' && 'bg-foreground text-background',
            it.state === 'todo' && 'border border-border text-muted',
            it.state === 'error' && 'bg-danger text-white')} aria-hidden>
            {it.state === 'done' ? <Check className="size-3" strokeWidth={3} /> : it.state === 'error' ? '!' : it.state === 'active' ? <Loader2 className="size-5 animate-spin" strokeWidth={2.5} /> : i + 1}
          </span>
          <div className="min-w-0">
            <div className={cx('text-sm', it.state === 'todo' ? 'text-muted' : 'text-foreground', (it.state === 'active' || it.state === 'current') && 'font-medium')}>
              {it.label}
              <span className="sr-only"> ({it.state === 'done' ? 'done' : it.state === 'active' ? 'in progress' : it.state === 'current' ? 'your turn' : it.state === 'error' ? 'failed' : 'not started'})</span>
            </div>
            {it.detail && <div className="text-xs text-muted mt-0.5">{it.detail}</div>}
          </div>
        </li>
      ))}
    </ol>
  );
}

/** Choice card (radio-like). */
export function Choice({ selected, onPress, title, desc, icon, badge, disabled, disabledReason }: {
  selected?: boolean; onPress?: () => void; title: ReactNode; desc?: ReactNode; icon?: ReactNode; badge?: ReactNode; disabled?: boolean; disabledReason?: ReactNode;
}) {
  return (
    <button type="button" disabled={disabled} onClick={onPress} aria-pressed={selected}
      className={cx('text-left w-full rounded-2xl border p-4 transition-colors flex gap-3 items-start outline-none focus-visible:ring-2 focus-visible:ring-focus',
        selected ? 'border-accent bg-accent-soft/40 ring-1 ring-accent' : 'border-border bg-surface hover:bg-default/50',
        disabled && 'opacity-55 cursor-not-allowed hover:bg-surface')}>
      {icon && <div className="shrink-0 mt-0.5">{icon}</div>}
      <div className="min-w-0 flex-1">
        <div className="flex items-center gap-2 flex-wrap">
          <span className="text-sm font-semibold text-foreground">{title}</span>
          {badge}
        </div>
        {desc && <div className="text-xs text-muted mt-1 leading-relaxed">{desc}</div>}
        {disabled && disabledReason && <div className="text-xs text-foreground/80 mt-1.5">{disabledReason}</div>}
      </div>
      <span className={cx('size-4 rounded-full border-2 shrink-0 mt-0.5 grid place-items-center', selected ? 'border-accent' : 'border-border')} aria-hidden>
        {selected && <span className="size-2 rounded-full bg-accent" />}
      </span>
    </button>
  );
}

/** Number stepper with a unit after it, e.g. [ − 20 + ] players. */
export function Num({ label, defaultValue, min = 0, max = 100000, step = 1, unit, isDisabled, width = 'w-[120px]', onChange }: {
  label: string; defaultValue: number; min?: number; max?: number; step?: number; unit?: ReactNode; isDisabled?: boolean; width?: string; onChange?: (v: number) => void;
}) {
  return (
    <span className="inline-flex items-center gap-2">
      <NumberField aria-label={label} defaultValue={defaultValue} minValue={min} maxValue={max} step={step} isDisabled={isDisabled} onChange={(v) => { if (onChange && !Number.isNaN(v)) onChange(v); }} className={cx('w-auto', width === 'w-[120px]' ? '' : '')}>
        <NumberField.Group className="w-auto"><NumberField.DecrementButton /><NumberField.Input className="text-center tabular-nums" style={{ width: `${max.toLocaleString('en-US').length + 1.5}ch` }} /><NumberField.IncrementButton /></NumberField.Group>
      </NumberField>
      {unit && <span className="text-sm text-muted whitespace-nowrap">{unit}</span>}
    </span>
  );
}
