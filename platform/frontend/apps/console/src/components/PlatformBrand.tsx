export const PLATFORM_NAME = '微言物联网平台';

export function PlatformMark({ className = '' }: { className?: string }) {
  return <img className={`platform-mark ${className}`} src="/brand/mark.svg" alt="" width="40" height="40" draggable={false} />;
}

export function PlatformBrand({ name = PLATFORM_NAME }: { name?: string }) {
  return <div className="platform-brand"><PlatformMark /><span>{name}</span></div>;
}
