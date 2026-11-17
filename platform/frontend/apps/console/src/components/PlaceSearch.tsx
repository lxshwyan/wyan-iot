import { useEffect, useRef, useState, type FormEvent } from 'react';
import { MapPin, Search } from 'lucide-react';
import { Button } from '@iot-platform/ui';
import { usePlatform } from '../app/PlatformContext';

export interface SelectedPlace { longitude: number; latitude: number; name?: string; address?: string; }
interface PlaceResult extends SelectedPlace { id: string; name: string; address: string; }
export function PlaceSearch({ onSelect, disabled = false }: { onSelect: (place: SelectedPlace) => void; disabled?: boolean }) {
  const platform = usePlatform(); const [query, setQuery] = useState(''); const [items, setItems] = useState<PlaceResult[] | null>(null); const [error, setError] = useState<string | null>(null); const [loading, setLoading] = useState(false);
  const controller = useRef<AbortController | null>(null);
  useEffect(() => () => controller.current?.abort(), []);
  async function search(event: FormEvent) {
    event.preventDefault(); if (query.trim().length < 2 || disabled) return;
    controller.current?.abort(); const request = new AbortController(); controller.current = request; setLoading(true); setError(null); setItems(null);
    try {
      const result = await platform.api.request<{ items: PlaceResult[] }>(`/api/v1/map/places?${new URLSearchParams({ tenantId: platform.tenantId, query: query.trim() })}`, { signal: request.signal });
      if (!request.signal.aborted) setItems(result.items);
    } catch (reason) { if (!request.signal.aborted) setError(reason instanceof Error ? reason.message : '地点搜索失败，可以直接在地图选点。'); }
    finally { if (!request.signal.aborted) setLoading(false); }
  }
  return <div className="place-search">
    <form onSubmit={(event) => void search(event)} className="place-search__form"><label><Search /><input type="search" aria-label="搜索地点或地址" placeholder="搜索小区、园区或地址" maxLength={120} value={query} disabled={disabled} onChange={(event) => setQuery(event.target.value)} /></label><Button type="submit" size="small" disabled={disabled || loading || query.trim().length < 2}>{loading ? '搜索中…' : '搜索'}</Button></form>
    {error ? <div className="place-search__error" role="alert">{error}</div> : null}
    {items ? <div className="place-search__results" aria-label="地点搜索结果">{items.map((place) => <button type="button" key={place.id} onClick={() => { onSelect(place); setItems(null); }}><MapPin /><span><strong>{place.name}</strong><small>{place.address}</small></span></button>)}{items.length === 0 ? <div role="status">未找到地点，可换一个关键词或直接在地图选点。</div> : null}<a href="https://www.openstreetmap.org/copyright" target="_blank" rel="noreferrer">© OpenStreetMap contributors</a></div> : null}
  </div>;
}
