export function formattedBytes(value: number) {
  if (value < 1_000) return `${value.toLocaleString()} B`;
  const [scale, unit] = value >= 10 ** 9 ? [10 ** 9, "gigabyte"]
    : value >= 10 ** 6 ? [10 ** 6, "megabyte"] : [10 ** 3, "kilobyte"];
  return new Intl.NumberFormat("en", { maximumFractionDigits: 1, style: "unit", unit }).format(value / scale);
}
