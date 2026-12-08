import './theme.js';
import './theme.css';
import '@umbraco-ui/uui';

import { manifests } from './extensions/manifests.js';
import { extensions } from './extensions/registry.js';
import './components/dashboard-app.js';

extensions.registerMany(manifests);
