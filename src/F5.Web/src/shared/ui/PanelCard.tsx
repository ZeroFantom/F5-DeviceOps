import type { ReactNode, ComponentPropsWithoutRef } from 'react';
import { ArrowUpRight, ChevronRight, type LucideIcon } from 'lucide-react';

interface CardProps {
  title: string;
  description?: ReactNode;
  icon: LucideIcon;
  action?: ReactNode;
  children?: ReactNode;
  className?: string;
}

export function PanelCard({ title, description, icon: Icon, action, children, className = '' }: CardProps) {
  return (
    <section className={'panel surface ' + className} data-slot="card">
      <header data-slot="card-header">
        <span className="surface-icon">
          <Icon size={21} aria-hidden="true" />
        </span>
        <div>
          <h2 data-slot="card-title">{title}</h2>
          {description && <p data-slot="card-description">{description}</p>}
        </div>
        {action && <div data-slot="card-action">{action}</div>}
      </header>
      {children && <div data-slot="card-content">{children}</div>}
    </section>
  );
}

export function ActionLink({ children, className = '', ...props }: ComponentPropsWithoutRef<'a'>) {
  const Icon = props.target === '_blank' ? ArrowUpRight : ChevronRight;
  return (
    <a {...props} className={'action destination ' + className}>
      <span>{children}</span>
      <Icon size={15} aria-hidden="true" />
    </a>
  );
}
