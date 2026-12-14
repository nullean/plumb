// <range-value> around a slider shows the number it is at. A custom element also wakes up in a fragment htmx swaps in.
customElements.define(
    'range-value',
    class extends HTMLElement {
        connectedCallback() {
            const slider = this.querySelector<HTMLInputElement>('input[type=range]')
            if (!slider || this.querySelector('output')) return
            const output = document.createElement('output')
            const show = () => (output.textContent = slider.value)
            slider.addEventListener('input', show)
            this.append(output)
            show()
        }
    },
)
