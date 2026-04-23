import { type ReactNode } from 'react';
import { useNavigate } from 'react-router-dom';
import ProgressBar from './ProgressBar';
import './PageShell.css';

interface Props {
  title: string;
  subtitle?: string;
  step: number;
  totalSteps: number;
  children: ReactNode;
  onNext?: () => void;
  onBack?: () => void;
  nextLabel?: string;
  backLabel?: string;
  nextDisabled?: boolean;
  hideBack?: boolean;
  extraButtons?: ReactNode;
}

export default function PageShell({
  title, subtitle, step, totalSteps, children,
  onNext, onBack, nextLabel = 'Next', backLabel = 'Back',
  nextDisabled = false, hideBack = false, extraButtons,
}: Props) {
  const navigate = useNavigate();

  const handleBack = () => {
    if (onBack) onBack();
    else navigate(-1);
  };

  return (
    <div className="page-shell">
      <ProgressBar current={step} total={totalSteps} />
      <div className="page-header">
        <h1>{title}</h1>
        {subtitle && <p className="page-subtitle">{subtitle}</p>}
      </div>
      <div className="page-content">
        {children}
      </div>
      <div className="page-nav">
        {!hideBack && (
          <button className="btn btn-secondary" onClick={handleBack}>
            {backLabel}
          </button>
        )}
        <div className="page-nav-spacer" />
        {extraButtons}
        {onNext && (
          <button className="btn btn-primary" onClick={onNext} disabled={nextDisabled}>
            {nextLabel}
          </button>
        )}
      </div>
    </div>
  );
}
