interface Props {
  options: string[];
  value: string;
  onChange: (v: string) => void;
  name: string;
}

export default function RadioGroup({ options, value, onChange, name }: Props) {
  return (
    <div className="radio-group">
      {options.map((opt) => (
        <label key={opt} className={`radio-option ${value === opt ? 'selected' : ''}`}>
          <input
            type="radio"
            name={name}
            value={opt}
            checked={value === opt}
            onChange={() => onChange(opt)}
          />
          <span>{opt}</span>
        </label>
      ))}
    </div>
  );
}
