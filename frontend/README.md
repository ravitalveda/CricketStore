# IPL Franchise Store Frontend

Standalone Angular + TypeScript storefront. Start the API first, then run:

```powershell
npm install
npm start
```

The app runs at `http://localhost:4200`. Configure its API base URL in `src/environments/environment.ts`.

```powershell
npm run build
npm test
```

The Angular `HttpClient` service owns the typed API contract, request timeout, transient retry, and demo shopper identity. Component tests use Jest with `jest-preset-angular`.
