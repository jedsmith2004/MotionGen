interface Props {
  options: string[];
  values: string[];
  onChange: (v: string[]) => void;
  name: string;
}

export default function CheckboxGroup({ options, values, onChange, name }: Props) {
  const toggle = (opt: string) => {
    if (values.includes(opt)) {
      onChange(values.filter((v) => v !== opt));
    } else {
      onChange([...values, opt]);
    }
  };

  return (
    <div className="checkbox-group">
      {options.map((opt) => (
        <label key={opt} className={`checkbox-option ${values.includes(opt) ? 'selected' : ''}`}>
          <input
            type="checkbox"
            name={name}
            value={opt}
            checked={values.includes(opt)}
            onChange={() => toggle(opt)}
          />
          <span>{opt}</span>
        </label>
      ))}
    </div>
  );
}
