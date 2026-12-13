import { Select } from "@mantine/core";
import { useCatalogServer } from "@/api/hooks";
import type { Permission } from "@/auth/permission";

interface DatabaseSelectProps {
  value: string | null;
  onChange: (value: string | null) => void;
  // Only databases where the user holds this permission are offered.
  permission: Permission;
}

export function DatabaseSelect({ value, onChange, permission }: DatabaseSelectProps) {
  const servers = useCatalogServer([permission]);

  const databaseOptions = (servers.data?.servers ?? []).flatMap((s) =>
    s.databases.map((d) => ({
      value: d.id,
      label: `${s.name} — ${d.displayName}`,
    })),
  );

  return (
    <Select
      placeholder="Select a database"
      data={databaseOptions}
      value={value}
      onChange={onChange}
      size="sm"
      searchable
      checkIconPosition="right"
      nothingFoundMessage="No database found"
    />
  );
}
