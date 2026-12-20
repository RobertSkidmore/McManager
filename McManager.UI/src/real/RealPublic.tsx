/* A free public address (playit.gg) for a server that only works on the home network. */
import { Button, Spinner, toast } from '@heroui/react';
import { ExternalLink, Globe } from 'lucide-react';
import { useEffect, useRef, useState } from 'react';
import { host, open, type Job } from './api';
import { refreshNow } from './live';

export function GoPublic({ id, size = 'md' }: { id: string; size?: 'sm' | 'md' }) {
  const [job, setJob] = useState<Job | null>(null);
  const [busy, setBusy] = useState(false);
  const live = useRef(true);
  useEffect(() => () => { live.current = false; }, []);

  const start = async () => {
    setBusy(true);
    try {
      const jid = await host.makePublic(id);
      while (live.current) {
        const j = await host.job(jid);
        if (!live.current) return;
        setJob(j);
        if (j.state !== 'running') {
          if (j.state === 'done') { toast.success('Friends anywhere can join now', { description: j.address ?? '' }); refreshNow(); }
          break;
        }
        await new Promise((r) => setTimeout(r, 1000));
      }
    } catch (e) { toast.danger('Couldn’t make an address', { description: String(e).replace(/^Error: /, '') }); }
    setBusy(false);
  };

  const step = job?.steps[0];
  if (busy && step?.state === 'needs-user' && step.url) {
    return (
      <div className="space-y-3">
        <p className="text-sm">playit.gg gives your server a free address. Approve it once in your browser (sign up is free), then come back here</p>
        <div className="flex flex-wrap gap-2">
          <Button size={size} variant="primary" onPress={() => open(step.url!)}>Approve in browser <ExternalLink className="size-3.5" /></Button>
          <Button size={size} variant="ghost" onPress={() => host.lanOnly(job!.id)}>Not now</Button>
        </div>
        <p className="text-xs text-muted inline-flex items-center gap-2"><Spinner size="sm" />{step.detail ?? 'Waiting for you to approve'}</p>
      </div>
    );
  }
  if (busy) return <p className="text-sm text-muted inline-flex items-center gap-2"><Spinner size="sm" />{step?.detail ?? 'Making your address'}</p>;
  return (
    <div className="space-y-2">
      {job && job.state !== 'done' && step?.detail && <p className="text-sm text-muted">{step.detail}</p>}
      <Button size={size} variant="secondary" onPress={start}><Globe className="size-4" />{job && job.state !== 'done' ? 'Try again' : 'Get a free address'}</Button>
    </div>
  );
}
