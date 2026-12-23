/**
 * Lista de recursos genérica (Doc 16 §5.1): tabla con carga vía TanStack
 * Query, ErrorPanel ante fallos y estado vacío en español.
 */
import { useQuery } from '@tanstack/react-query';
import type { AuthClient } from '../auth/authClient';
import { ErrorPanel } from './ErrorPanel';
import { common } from '../i18n-es/messages';

/** Columna de la tabla de recursos. */
export interface ResourceColumn<T> {
  key: string;
  label: string;
  /** Renderiza la celda (por defecto, el valor plano). */
  render?: (row: T) => React.ReactNode;
}

/** Props de la lista de recursos. */
export interface ResourceListProps<T> {
  client: AuthClient;
  /** Ruta del API (p. ej. /api/v1/companies). */
  path: string;
  /** Clave de caché de TanStack Query. */
  queryKey: string;
  /** Columnas de la tabla. */
  columns: Array<ResourceColumn<T>>;
  /** Extrae las filas de la respuesta (por defecto, un array o `{ items }`). */
  selectRows?: (data: unknown) => T[];
  /** Clave única de cada fila. */
  rowKey: (row: T) => string;
  /** Texto para el estado vacío (opcional). */
  emptyMessage?: string;
}

/** Filas de una respuesta de lista simple o paginada (`{ items }`). */
function defaultRows<T>(data: unknown): T[] {
  if (Array.isArray(data)) {
    return data as T[];
  }
  const items = (data as { items?: unknown } | null | undefined)?.items;
  return Array.isArray(items) ? (items as T[]) : [];
}

/** Lista de recursos con manejo de carga, error y vacío (Doc 16 §5.1). */
export function ResourceList<T>({
  client,
  path,
  queryKey,
  columns,
  rowKey,
  selectRows = defaultRows,
  emptyMessage = common.noResults
}: ResourceListProps<T>): React.JSX.Element {
  const { data, isLoading, error, refetch } = useQuery({
    queryKey: [queryKey],
    queryFn: async () => {
      const result = await client.get<unknown>(path);
      return result.data;
    }
  });

  if (isLoading) {
    return (
      <section role="status">
        <p>{common.loading}</p>
      </section>
    );
  }

  if (error !== null) {
    return <ErrorPanel error={error} onRetry={() => void refetch()} />;
  }

  const rows = selectRows(data);

  if (rows.length === 0) {
    return (
      <section>
        <p>{emptyMessage}</p>
      </section>
    );
  }

  return (
    <table className="cmp-resource-list">
      <thead>
        <tr>
          {columns.map((column) => (
            <th key={column.key}>{column.label}</th>
          ))}
        </tr>
      </thead>
      <tbody>
        {rows.map((row) => (
          <tr key={rowKey(row)}>
            {columns.map((column) => (
              <td key={column.key}>
                {column.render !== undefined ? column.render(row) : String(row[column.key as keyof T] ?? '')}
              </td>
            ))}
          </tr>
        ))}
      </tbody>
    </table>
  );
}
