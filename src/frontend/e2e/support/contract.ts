/**
 * Validador del contrato OpenAPI (Doc 17 §2.1): el doble del API no puede
 * aceptar ni responder nada que `cmp-api.v1.yaml` no describa, para que la
 * suite detecte divergencias entre la SPA y el contrato.
 */
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { Ajv2020, type ValidateFunction } from 'ajv/dist/2020.js';
import addFormats from 'ajv-formats';
import { parse } from 'yaml';

type Json = Record<string, unknown>;

const SPEC_PATH = fileURLToPath(new URL('../../../../contracts/openapi/v1/cmp-api.v1.yaml', import.meta.url));

/**
 * Brecha conocida: Doc 16 E2E-7 abre el PDF desde la factura, pero
 * InvoiceSummary no publica aún la referencia al documento. La suite añade este
 * único campo; eliminarlo de aquí cuando el contrato lo incorpore.
 */
const CONTRACT_GAPS: Array<(spec: Json) => void> = [
  (spec) => {
    const schemas = (spec['components'] as { schemas: Record<string, { properties: Json }> }).schemas;
    const invoice = schemas['InvoiceSummary'];
    if (invoice === undefined || 'documentId' in invoice.properties) {
      throw new Error('InvoiceSummary.documentId ya está en el contrato: elimine la brecha de contract.ts.');
    }
    invoice.properties['documentId'] = { type: 'string', format: 'uuid' };
  }
];

export class Contract {
  private readonly spec: Json;
  private readonly ajv = new Ajv2020({ strict: false, allErrors: true, validateSchema: false });
  private readonly validators = new Map<string, ValidateFunction>();

  constructor() {
    this.spec = parse(readFileSync(SPEC_PATH, 'utf8')) as Json;
    CONTRACT_GAPS.forEach((apply) => apply(this.spec));
    addFormats.default(this.ajv);
    this.ajv.addSchema({ $id: 'cmp', ...this.spec });
  }

  /** Violaciones de la petición: operación inexistente, tipo de contenido o cuerpo. */
  checkRequest(method: string, path: string, contentType: string | undefined, body: unknown): string[] {
    const pointer = this.operation(method, path);
    if (pointer === null) {
      return [`${method} ${path}: la operación no existe en el contrato`];
    }
    const operation = this.resolve(pointer) as { requestBody?: { required?: boolean } };
    if (body === undefined) {
      return operation.requestBody?.required === true ? [`${method} ${path}: falta el cuerpo obligatorio`] : [];
    }
    if (contentType?.startsWith('application/json') !== true) {
      return [`${method} ${path}: Content-Type "${contentType ?? ''}" en lugar de application/json (415)`];
    }
    return this.validate(`${method} ${path} (petición)`, `${pointer}/requestBody`, body);
  }

  /** Violaciones de la respuesta: estado no documentado o cuerpo fuera de esquema. */
  checkResponse(method: string, path: string, status: number, body: unknown): string[] {
    const pointer = this.operation(method, path);
    // El manejador global de errores puede responder 500 en cualquier operación y
    // el middleware de autenticación 401 en cualquiera que exija Bearer.
    const secured = pointer !== null && (this.resolve(pointer) as { security?: unknown }).security !== undefined;
    const documented = pointer !== null && status !== 500 && !(status === 401 && secured);
    const responsePointer = documented ? `${pointer}/responses/${status}` : '/components/responses/Problem';
    if (documented && this.resolve(responsePointer) === undefined) {
      return [`${method} ${path}: el estado ${status} no está documentado`];
    }
    return body === undefined ? [] : this.validate(`${method} ${path} → ${status}`, responsePointer, body);
  }

  private validate(label: string, container: string, body: unknown): string[] {
    const reference = (this.resolve(container) as { $ref?: string }).$ref;
    const base = reference !== undefined ? reference.slice(1) : container;
    const media = Object.keys((this.resolve(base) as { content?: Json }).content ?? {}).find((type) =>
      type.includes('json')
    );
    if (media === undefined) {
      return [`${label}: el contrato no define un cuerpo JSON`];
    }
    const schemaPointer = `${base}/content/${escapePointer(media)}/schema`;
    let validator = this.validators.get(schemaPointer);
    if (validator === undefined) {
      validator = this.ajv.compile({ $ref: `cmp#${encodeURI(schemaPointer)}` });
      this.validators.set(schemaPointer, validator);
    }
    return validator(body) ? [] : [`${label}: ${this.ajv.errorsText(validator.errors)}`];
  }

  /** Puntero JSON de la operación cuya plantilla coincide con la ruta. */
  private operation(method: string, path: string): string | null {
    const paths = this.spec['paths'] as Record<string, Json>;
    const matches = Object.keys(paths).filter(
      (template) =>
        new RegExp(`^${template.replace(/\{[^}]+\}/g, '[^/]+')}$`).test(path) &&
        method.toLowerCase() in (paths[template] ?? {})
    );
    // Una ruta literal gana a una con parámetros.
    const [best] = matches.sort((a, b) => a.split('{').length - b.split('{').length);
    return best !== undefined ? `/paths/${escapePointer(best)}/${method.toLowerCase()}` : null;
  }

  private resolve(pointer: string): unknown {
    return pointer
      .split('/')
      .slice(1)
      .reduce<unknown>(
        (node, key) => (node as Json | undefined)?.[key.replace(/~1/g, '/').replace(/~0/g, '~')],
        this.spec
      );
  }
}

function escapePointer(segment: string): string {
  return segment.replace(/~/g, '~0').replace(/\//g, '~1');
}
