import { mountApplication } from '../src';
import { referenceFixtures } from './reference-fixtures';

mountApplication({ title: 'Synthetic reference tests', screens: referenceFixtures });
