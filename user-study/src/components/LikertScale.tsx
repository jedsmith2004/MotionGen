import './LikertScale.css';

interface Props {
  points: 5 | 7 | 21;
  value: number | null;
  onChange: (v: number) => void;
  lowLabel?: string;
  highLabel?: string;
  midLabel?: string;
  id?: string;
  showNA?: boolean;
  naSelected?: boolean;
  onNAChange?: (v: boolean) => void;
}

export default function LikertScale({
  points, value, onChange, lowLabel, highLabel, midLabel, id, showNA, naSelected, onNAChange,
}: Props) {
  const mid = Math.ceil(points / 2);
  const items = Array.from({ length: points }, (_, i) => i + 1);

  return (
    <div className="likert-scale" id={id}>
      <div className="likert-labels">
        {lowLabel && <span className="likert-label-low">{lowLabel}</span>}
        {midLabel && <span className="likert-label-mid">{midLabel}</span>}
        {highLabel && <span className="likert-label-high">{highLabel}</span>}
      </div>
      <div className="likert-options">
        {items.map((n) => (
          <label key={n} className={`likert-option ${value === n && !naSelected ? 'selected' : ''}`}>
            <input
              type="radio"
              name={id}
              checked={value === n && !naSelected}
              onChange={() => {
                onChange(n);
                onNAChange?.(false);
              }}
            />
            <span className="likert-number">{n}</span>
            {points <= 7 && n === 1 && lowLabel && <span className="likert-inline-label">{lowLabel}</span>}
            {points <= 7 && n === mid && midLabel && <span className="likert-inline-label">{midLabel}</span>}
            {points <= 7 && n === points && highLabel && <span className="likert-inline-label">{highLabel}</span>}
          </label>
        ))}
        {showNA && (
          <label className={`likert-option likert-na ${naSelected ? 'selected' : ''}`}>
            <input
              type="radio"
              name={id}
              checked={naSelected}
              onChange={() => onNAChange?.(true)}
            />
            <span className="likert-number">N/A</span>
          </label>
        )}
      </div>
    </div>
  );
}
