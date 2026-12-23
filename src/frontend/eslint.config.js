import js from '@eslint/js';
import tseslint from 'typescript-eslint';

// ESLint flat config del frontend administrativo CMP (Doc 16 §2).
export default tseslint.config(
  { ignores: ['dist/', 'playwright-report/', 'test-results/', 'src/shared/api/schema.d.ts', 'src/shared/api/generated/'] },
  js.configs.recommended,
  ...tseslint.configs.recommended,
  {
    rules: {
      // Regla 8 del Playbook: prohibido persistir tokens en almacenamiento web.
      'no-restricted-globals': [
        'error',
        { name: 'localStorage', message: 'Prohibido por Doc 16 §4: los tokens viven solo en memoria.' },
        { name: 'sessionStorage', message: 'Prohibido por Doc 16 §4: los tokens viven solo en memoria.' }
      ],
      // Parámetros no usados a propósito (mocks de fetch) se marcan con guion bajo.
      '@typescript-eslint/no-unused-vars': [
        'error',
        { argsIgnorePattern: '^_', varsIgnorePattern: '^_' }
      ]
    }
  }
);
