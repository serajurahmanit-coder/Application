import { Component } from '@angular/core';
import { RouterLink } from '@angular/router';

@Component({
  selector: 'aside[appBrandPanel]',
  imports: [RouterLink],
  templateUrl: './brand-panel.component.html',
  host: { class: 'brand-panel', 'aria-label': 'Welcome to Workspace' },
})
export class BrandPanel {}
