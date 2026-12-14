// <char-count max="80"> around a text field says how much room is left. A custom element also wakes up in a fragment htmx swaps in.
customElements.define(
    'char-count',
    class extends HTMLElement {
        connectedCallback() {
            const field = this.querySelector<HTMLInputElement | HTMLTextAreaElement>('input, textarea')
            if (!field || this.querySelector('output')) return
            const max = Number(this.getAttribute('max'))
            const left = document.createElement('output')
            const show = () => (left.textContent = `${max - field.value.length} characters left`)
            field.addEventListener('input', show)
            this.append(left)
            show()
        }
    },
)
