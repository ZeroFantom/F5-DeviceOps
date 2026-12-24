export function Icon({ path }: { path: string }) {
  return (
    <svg
      aria-hidden="true"
      viewBox="0 0 24 24"
      fill="none"
      stroke="currentColor"
      strokeWidth="1.7"
      strokeLinecap="round"
      strokeLinejoin="round"
    >
      <path d={path} />
    </svg>
  );
}
export function Brand() {
  return (
    <div className="brand">
      <b>F5</b>
      <div>
        DeviceOps<small>LOCAL · УПРАВЛЕНИЕ</small>
      </div>
    </div>
  );
}
