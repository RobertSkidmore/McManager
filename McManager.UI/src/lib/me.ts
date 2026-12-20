import { personas } from '../data/mock';
import { useNav } from './router';

/** The signed-in person for the current prototype role (or the brand-new user). */
export function useMe() {
  const { role, route } = useNav();
  const isNew = route.q.get('empty') === 'new' || route.q.get('who') === 'new';
  return { ...(isNew ? personas.new : personas[role]), isNew };
}
